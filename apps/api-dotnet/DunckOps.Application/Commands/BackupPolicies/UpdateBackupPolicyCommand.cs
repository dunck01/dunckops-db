using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Application.Commands.BackupPolicies;

public record BackupPolicyUpdateResult(bool Success);

public record UpdateBackupPolicyCommand(
    Guid CompanyId,
    Guid UserId,
    Guid PolicyId,
    string Schedule,
    string RetentionMode,
    int RetentionValue,
    bool PitrEnabled,
    int WalIntervalSeconds,
    bool AutoHealOnValidationFailure,
    Guid? ProjectId,
    Guid? DatabaseInstanceId,
    int? GfsDaily = null,
    int? GfsWeekly = null,
    int? GfsMonthly = null,
    int? GfsHourly = null,
    int? GfsYearly = null,
    int? MaxBackupMiB = null
) : IRequest<BackupPolicyUpdateResult>;

public class UpdateBackupPolicyCommandHandler : IRequestHandler<UpdateBackupPolicyCommand, BackupPolicyUpdateResult>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IControlPlaneOrchestrator _orchestrator;
    private readonly IBackgroundJobService _backgroundJobService;

    public UpdateBackupPolicyCommandHandler(
        IApplicationDbContext context,
        IAuthorizationService authorizationService,
        IControlPlaneOrchestrator orchestrator,
        IBackgroundJobService backgroundJobService)
    {
        _context = context;
        _authorizationService = authorizationService;
        _orchestrator = orchestrator;
        _backgroundJobService = backgroundJobService;
    }

    public async Task<BackupPolicyUpdateResult> Handle(UpdateBackupPolicyCommand request, CancellationToken cancellationToken)
    {
        if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
        {
            throw new ForbiddenException("Forbidden");
        }

        if (!Enum.TryParse<Domain.Enums.RetentionMode>(request.RetentionMode, true, out var retentionMode))
        {
            throw new ArgumentException("Invalid retention mode");
        }

        var gfs = retentionMode == Domain.Enums.RetentionMode.Gfs;
        var policy = await _context.BackupPolicys
            .FirstOrDefaultAsync(p => p.Id == request.PolicyId && p.CompanyId == request.CompanyId, cancellationToken);

        if (policy == null) return new BackupPolicyUpdateResult(false);

        bool pitrJustEnabled = !policy.PitrEnabled && request.PitrEnabled;

        policy.Schedule = request.Schedule;
        policy.RetentionMode = retentionMode;
        policy.RetentionValue = request.RetentionValue;
        policy.GfsDaily = gfs ? request.GfsDaily : null;
        policy.GfsWeekly = gfs ? request.GfsWeekly ?? 0 : null;
        policy.GfsMonthly = gfs ? request.GfsMonthly ?? 0 : null;
        policy.GfsHourly = gfs ? request.GfsHourly ?? 0 : null;
        policy.GfsYearly = gfs ? request.GfsYearly ?? 0 : null;
        policy.MaxBackupMiB = request.MaxBackupMiB;
        policy.PitrEnabled = request.PitrEnabled;
        policy.WalIntervalSeconds = request.WalIntervalSeconds;
        policy.AutoHealOnValidationFailure = request.AutoHealOnValidationFailure;
        policy.ProjectId = request.ProjectId;
        policy.DatabaseInstanceId = request.DatabaseInstanceId;
        policy.MarkAsUpdated();

        await _context.SaveChangesAsync(cancellationToken);

        if (policy.DatabaseInstanceId.HasValue)
        {
            var database = await _context.DatabaseInstances
                .Include(d => d.StorageConfig)
                    .ThenInclude(sc => sc!.AccessKeySecret)
                .Include(d => d.StorageConfig)
                    .ThenInclude(sc => sc!.SecretKeySecret)
                .Include(d => d.BackupEncryptionSecret)
                .Include(d => d.ConnectionSecret)
                .FirstOrDefaultAsync(d => d.Id == policy.DatabaseInstanceId.Value && d.CompanyId == request.CompanyId, cancellationToken);

            if (database != null)
            {
                if (database.Engine == DunckOps.Domain.Enums.DatabaseEngine.Postgresql &&
                    !await DunckOps.Application.Common.Helpers.ManagedClusterDatabase.SharesClusterAsync(_context, database, cancellationToken))
                {
                    var orchestratorResult = await _orchestrator.ApplyBackupPolicySettingsAsync(database, policy, cancellationToken);
                    if (!orchestratorResult.Success)
                    {
                        throw new InvalidOperationException($"Failed to apply backup policy settings: {orchestratorResult.Error}");
                    }

                    if (orchestratorResult.Status == "needs_restart")
                    {
                        var restartResult = await _orchestrator.RestartDatabaseContainerAsync(database, cancellationToken);
                        if (!restartResult.Success)
                        {
                            throw new InvalidOperationException($"Failed to restart database container after updating backup policy: {restartResult.Error}");
                        }
                    }

                    if (policy.PitrEnabled)
                    {
                        var verificationResult = await _orchestrator.VerifyPitrWalArchiveAsync(database, cancellationToken);
                        if (!verificationResult.Success)
                        {
                            throw new InvalidOperationException($"Failed to verify PITR WAL archive after updating backup policy: {verificationResult.Error}");
                        }
                    }
                }

                if (pitrJustEnabled)
                {
                    var backup = new DunckOps.Domain.Entities.Backup
                    {
                        CompanyId = request.CompanyId,
                        DatabaseInstanceId = database.Id,
                        StorageConfigId = database.StorageConfigId,
                        BackupName = $"InitialPitrBaseBackup_{DateTime.UtcNow:yyyyMMddHHmmss}",
                        Type = DunckOps.Domain.Enums.BackupType.Full,
                        Status = DunckOps.Domain.Enums.JobStatus.Pending,
                        UserId = request.UserId,
                        CorrelationId = Guid.NewGuid(),
                        EncryptionSecretId = database.BackupEncryptionSecretId
                    };

                    _context.Backups.Add(backup);
                    await _context.SaveChangesAsync(cancellationToken);

                    _backgroundJobService.EnqueueBackupJob(backup.Id.ToString(), "full");
                }
            }
        }

        return new BackupPolicyUpdateResult(true);
    }
}
