using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.BackupPolicies;

public record CreateBackupPolicyCommand(
    Guid CompanyId,
    Guid UserId,
    string Schedule,
    string RetentionMode,
    int RetentionValue,
    bool PitrEnabled,
    int WalIntervalSeconds,
    bool AutoHealOnValidationFailure,
    Guid? ProjectId,
    Guid? DatabaseInstanceId
) : IRequest<Guid>;

public class CreateBackupPolicyCommandHandler : IRequestHandler<CreateBackupPolicyCommand, Guid>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IControlPlaneOrchestrator _orchestrator;

    public CreateBackupPolicyCommandHandler(IApplicationDbContext context, IAuthorizationService authorizationService, IControlPlaneOrchestrator orchestrator)
    {
        _context = context;
        _authorizationService = authorizationService;
        _orchestrator = orchestrator;
    }

    public async Task<Guid> Handle(CreateBackupPolicyCommand request, CancellationToken cancellationToken)
    {
        if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
        {
            throw new ForbiddenException("Forbidden");
        }

        if (!Enum.TryParse<Domain.Enums.RetentionMode>(request.RetentionMode, true, out var retentionMode))
        {
            throw new ArgumentException("Invalid retention mode");
        }

        var policy = new BackupPolicy
        {
            CompanyId = request.CompanyId,
            ProjectId = request.ProjectId,
            DatabaseInstanceId = request.DatabaseInstanceId,
            Schedule = request.Schedule,
            RetentionMode = retentionMode,
            RetentionValue = request.RetentionValue,
            PitrEnabled = request.PitrEnabled,
            WalIntervalSeconds = request.WalIntervalSeconds,
            AutoHealOnValidationFailure = request.AutoHealOnValidationFailure
        };

        _context.BackupPolicys.Add(policy);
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

            if (database != null && database.Engine == DunckOps.Domain.Enums.DatabaseEngine.Postgresql &&
                !await DunckOps.Application.Common.Helpers.ManagedClusterDatabase.SharesClusterAsync(_context, database, cancellationToken))
            {
                var result = await _orchestrator.ApplyBackupPolicySettingsAsync(database, policy, cancellationToken);
                if (!result.Success)
                {
                    throw new InvalidOperationException($"Failed to apply backup policy settings: {result.Error}");
                }

                if (result.Status == "needs_restart")
                {
                    var restartResult = await _orchestrator.RestartDatabaseContainerAsync(database, cancellationToken);
                    if (!restartResult.Success)
                    {
                        throw new InvalidOperationException($"Failed to restart database container after applying backup policy: {restartResult.Error}");
                    }
                }

                if (policy.PitrEnabled)
                {
                    var verificationResult = await _orchestrator.VerifyPitrWalArchiveAsync(database, cancellationToken);
                    if (!verificationResult.Success)
                    {
                        throw new InvalidOperationException($"Failed to verify PITR WAL archive after applying backup policy: {verificationResult.Error}");
                    }
                }
            }
        }

        return policy.Id;
    }
}
