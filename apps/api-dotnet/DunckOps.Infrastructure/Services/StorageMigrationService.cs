using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DunckOps.Infrastructure.Services;

public sealed class StorageMigrationService : IStorageMigrationService
{
    private readonly IApplicationDbContext _context;
    private readonly IControlPlaneOrchestrator _orchestrator;
    private readonly IBackgroundJobService _backgroundJobService;
    private readonly ILogger<StorageMigrationService> _logger;

    public StorageMigrationService(
        IApplicationDbContext context,
        IControlPlaneOrchestrator orchestrator,
        IBackgroundJobService backgroundJobService,
        ILogger<StorageMigrationService> logger)
    {
        _context = context;
        _orchestrator = orchestrator;
        _backgroundJobService = backgroundJobService;
        _logger = logger;
    }

    public async Task<StorageMigrationResult> ExecuteAsync(
        StorageMigrationRequest request,
        CancellationToken cancellationToken)
    {
        var database = await _context.DatabaseInstances
            .Include(d => d.Server)
            .Include(d => d.ConnectionSecret)
            .Include(d => d.BackupEncryptionSecret)
            .FirstOrDefaultAsync(d => d.Id == request.DatabaseId, cancellationToken)
            ?? throw new InvalidOperationException($"Database {request.DatabaseId} not found.");

        if (database.StorageConfigId != request.SourceStorageConfigId)
        {
            throw new InvalidOperationException("Database storage changed after this migration was scheduled.");
        }

        var storages = await _context.StorageConfigs
            .Include(s => s.AccessKeySecret)
            .Include(s => s.SecretKeySecret)
            .Where(s => s.Id == request.SourceStorageConfigId || s.Id == request.TargetStorageConfigId)
            .ToListAsync(cancellationToken);
        var sourceStorage = storages.FirstOrDefault(s => s.Id == request.SourceStorageConfigId)
            ?? throw new InvalidOperationException("Source storage not found.");
        var targetStorage = storages.FirstOrDefault(s => s.Id == request.TargetStorageConfigId)
            ?? throw new InvalidOperationException("Target storage not found.");
        if (sourceStorage.CompanyId != database.CompanyId || targetStorage.CompanyId != database.CompanyId)
        {
            throw new InvalidOperationException("Source and target storages must belong to the database company.");
        }

        var policy = await _context.BackupPolicys
            .FirstOrDefaultAsync(p => p.DatabaseInstanceId == database.Id && p.PitrEnabled, cancellationToken);

        var backupWaitDeadline = DateTime.UtcNow.AddMinutes(10);
        while (await _context.Backups.AnyAsync(
                   b => b.DatabaseInstanceId == database.Id && b.Status == JobStatus.Running,
                   cancellationToken))
        {
            if (DateTime.UtcNow >= backupWaitDeadline)
            {
                throw new InvalidOperationException("Timed out waiting for active backups before storage migration.");
            }

            await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
        }

        var targetRuntimeApplied = false;
        var cutoverCommitted = false;
        try
        {
            if (policy != null)
            {
                database.StorageConfig = targetStorage;
                targetRuntimeApplied = true;
                var applyResult = await _orchestrator.ApplyBackupPolicySettingsAsync(database, policy, cancellationToken);
                if (!applyResult.Success)
                {
                    throw new InvalidOperationException($"Failed to apply backup policy to target storage: {applyResult.Error}");
                }
                if (applyResult.Status == "needs_restart")
                {
                    var restartResult = await _orchestrator.RestartDatabaseContainerAsync(database, cancellationToken);
                    if (!restartResult.Success)
                    {
                        throw new InvalidOperationException($"Failed to restart database after storage migration: {restartResult.Error}");
                    }
                }

                var targetVerification = await _orchestrator.VerifyPitrWalArchiveAsync(database, cancellationToken);
                if (!targetVerification.Success)
                {
                    throw new InvalidOperationException($"Failed to verify WAL archival in target storage: {targetVerification.Error}");
                }
            }

            database.UpdateStorageConfig(targetStorage.Id);
            database.StorageConfig = targetStorage;

            var baseBackup = new Backup
            {
                CompanyId = database.CompanyId,
                DatabaseInstanceId = database.Id,
                StorageConfigId = targetStorage.Id,
                BackupName = $"StorageChangeBaseBackup_{DateTime.UtcNow:yyyyMMddHHmmss}",
                Type = BackupType.Full,
                Status = JobStatus.Pending,
                UserId = request.UserId,
                CorrelationId = Guid.NewGuid(),
                EncryptionSecretId = database.BackupEncryptionSecretId
            };
            _context.Backups.Add(baseBackup);

            await _context.SaveChangesAsync(cancellationToken);
            cutoverCommitted = true;

            var baseBackupEnqueued = false;
            Exception? enqueueError = null;
            for (var attempt = 1; attempt <= 3 && !baseBackupEnqueued; attempt++)
            {
                try
                {
                    _backgroundJobService.EnqueueBackupJob(baseBackup.Id.ToString(), "full");
                    baseBackupEnqueued = true;
                }
                catch (Exception ex)
                {
                    enqueueError = ex;
                    if (attempt < 3)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(attempt), CancellationToken.None);
                    }
                }
            }

            if (!baseBackupEnqueued)
            {
                baseBackup.Status = JobStatus.Failed;
                baseBackup.ErrorMessage = "Storage alterado, mas não foi possível enfileirar o backup full inicial.";
                baseBackup.CompletedAt = DateTime.UtcNow;
                await _context.SaveChangesAsync(CancellationToken.None);
                _logger.LogError(
                    enqueueError,
                    "Storage changed, but base backup {BackupId} could not be enqueued after three attempts.",
                    baseBackup.Id);
            }

            return new StorageMigrationResult(
                database.Id,
                sourceStorage.Id,
                targetStorage.Id,
                baseBackup.Id,
                baseBackupEnqueued);
        }
        catch (Exception migrationError) when (targetRuntimeApplied && !cutoverCommitted && policy != null)
        {
            database.StorageConfig = sourceStorage;
            var rollbackToken = CancellationToken.None;
            try
            {
                var rollbackResult = await _orchestrator.ApplyBackupPolicySettingsAsync(database, policy, rollbackToken);
                if (!rollbackResult.Success)
                {
                    throw new InvalidOperationException(rollbackResult.Error ?? "Unknown rollback error.");
                }

                if (rollbackResult.Status == "needs_restart")
                {
                    var restartResult = await _orchestrator.RestartDatabaseContainerAsync(database, rollbackToken);
                    if (!restartResult.Success)
                    {
                        throw new InvalidOperationException(restartResult.Error ?? "Unknown rollback restart error.");
                    }
                }

                var rollbackVerification = await _orchestrator.VerifyPitrWalArchiveAsync(database, rollbackToken);
                if (!rollbackVerification.Success)
                {
                    throw new InvalidOperationException(
                        rollbackVerification.Error ?? "Failed to verify WAL archival after restoring source storage.");
                }
            }
            catch (Exception rollbackError)
            {
                _logger.LogCritical(rollbackError, "Failed to restore source storage runtime for database {DatabaseId}.", database.Id);
                throw new StorageRuntimeRollbackException(
                    "Storage migration failed and source runtime rollback also failed.",
                    new AggregateException(migrationError, rollbackError));
            }

            throw;
        }
    }
}
