using System;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

public record UpdateDatabaseStorageCommand(
    Guid CompanyId,
    Guid UserId,
    Guid DatabaseId,
    Guid? StorageConfigId
) : IRequest<bool>;

public class UpdateDatabaseStorageCommandHandler : IRequestHandler<UpdateDatabaseStorageCommand, bool>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IControlPlaneOrchestrator _orchestrator;
    private readonly IBackgroundJobService _backgroundJobService;

    public UpdateDatabaseStorageCommandHandler(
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

    public async Task<bool> Handle(UpdateDatabaseStorageCommand request, CancellationToken cancellationToken)
    {
        if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
        {
            throw new ForbiddenException();
        }

        var database = await _context.DatabaseInstances
            .Include(d => d.Server)
            .Include(d => d.ConnectionSecret)
            .Include(d => d.BackupEncryptionSecret)
            .FirstOrDefaultAsync(d => d.Id == request.DatabaseId && d.CompanyId == request.CompanyId, cancellationToken);

        if (database == null)
        {
            return false;
        }

        var storageChanged = database.StorageConfigId != request.StorageConfigId;

        if (!storageChanged)
        {
            return true;
        }

        StorageConfig? storageConfig = null;

        if (request.StorageConfigId.HasValue)
        {
            storageConfig = await _context.StorageConfigs
                .Include(sc => sc.AccessKeySecret)
                .Include(sc => sc.SecretKeySecret)
                .FirstOrDefaultAsync(sc => sc.Id == request.StorageConfigId.Value && sc.CompanyId == request.CompanyId, cancellationToken);

            if (storageConfig == null)
            {
                throw new NotFoundException("Storage config not found or unauthorized.");
            }

        }

        if (database.StorageConfigId.HasValue && request.StorageConfigId.HasValue)
        {
            var databaseIdPayload = $"\"DatabaseId\":\"{database.Id}\"";
            var migrationAlreadyQueued = await _context.JobExecutions.AnyAsync(j =>
                j.CompanyId == request.CompanyId &&
                j.Type == "storage_migration" &&
                (j.Status == JobStatus.Pending ||
                 j.Status == JobStatus.Running ||
                 j.Status == JobStatus.PauseRequested ||
                 j.Status == JobStatus.Paused ||
                 j.Status == JobStatus.CancellationRequested) &&
                j.PayloadJson != null &&
                j.PayloadJson.Contains(databaseIdPayload), cancellationToken);
            if (migrationAlreadyQueued)
            {
                throw new InvalidOperationException("A storage migration is already pending or running for this database.");
            }

            var migrationRequest = new StorageMigrationRequest(
                database.Id,
                database.StorageConfigId.Value,
                request.StorageConfigId.Value,
                request.UserId);
            var execution = new JobExecution
            {
                CompanyId = request.CompanyId,
                ProjectId = database.ProjectId,
                Type = "storage_migration",
                Status = JobStatus.Pending,
                QueueName = "critical",
                PayloadJson = JsonSerializer.Serialize(migrationRequest),
                RetryCount = 0,
                MaxRetries = 3
            };
            _context.JobExecutions.Add(execution);
            await _context.SaveChangesAsync(cancellationToken);
            try
            {
                _backgroundJobService.EnqueueExecutionJob(execution.Id, execution.QueueName);
            }
            catch
            {
                execution.Status = JobStatus.Failed;
                execution.ErrorMessage = "Failed to enqueue storage migration.";
                execution.FinishedAt = DateTime.UtcNow;
                await _context.SaveChangesAsync(cancellationToken);
                throw;
            }
            return true;
        }

        database.UpdateStorageConfig(request.StorageConfigId);
        database.StorageConfig = storageConfig;

        var policy = await _context.BackupPolicys
            .FirstOrDefaultAsync(p => p.DatabaseInstanceId == database.Id && p.PitrEnabled, cancellationToken);

        if (policy != null && database.Engine == DatabaseEngine.Postgresql)
        {
            var result = await _orchestrator.ApplyBackupPolicySettingsAsync(database, policy, cancellationToken);
            if (!result.Success)
            {
                throw new InvalidOperationException($"Failed to reapply backup policy settings after storage change: {result.Error}");
            }

            if (result.Status == "needs_restart")
            {
                var restartResult = await _orchestrator.RestartDatabaseContainerAsync(database, cancellationToken);
                if (!restartResult.Success)
                {
                    throw new InvalidOperationException($"Failed to restart database container after storage change: {restartResult.Error}");
                }
            }

            if (request.StorageConfigId.HasValue)
            {
                var verificationResult = await _orchestrator.VerifyPitrWalArchiveAsync(database, cancellationToken);
                if (!verificationResult.Success)
                {
                    throw new InvalidOperationException($"Failed to verify PITR WAL archive after storage change: {verificationResult.Error}");
                }
            }
        }

        Backup? baseBackup = null;
        if (storageChanged && request.StorageConfigId.HasValue && policy != null)
        {
            baseBackup = new Backup
            {
                CompanyId = request.CompanyId,
                DatabaseInstanceId = database.Id,
                StorageConfigId = request.StorageConfigId,
                BackupName = $"StorageChangeBaseBackup_{DateTime.UtcNow:yyyyMMddHHmmss}",
                Type = BackupType.Full,
                Status = JobStatus.Pending,
                UserId = request.UserId,
                CorrelationId = Guid.NewGuid(),
                EncryptionSecretId = database.BackupEncryptionSecretId
            };
            _context.Backups.Add(baseBackup);
        }

        _context.DatabaseInstances.Update(database);
        await _context.SaveChangesAsync(cancellationToken);

        if (baseBackup != null)
        {
            _backgroundJobService.EnqueueBackupJob(baseBackup.Id.ToString(), "full");
        }

        return true;
    }
}
