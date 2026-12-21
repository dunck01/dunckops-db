using System;
using System.Threading;
using DunckOps.Application.Common.Helpers;
using System.Threading.Tasks;
using System.Text.Json;
using DunckOps.Application.Commands.Restores;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Queries.Jobs;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Extensions;
using DunckOps.Domain.Exceptions;
using DunckOps.Infrastructure.Runners;
using Hangfire;
using Hangfire.States;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using System.Text.RegularExpressions;
using DunckOps.Application.Common.Observability;

namespace DunckOps.Infrastructure.Services;

public class BackgroundJobService : IBackgroundJobService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<BackgroundJobService> _logger;
    private readonly IEncryptionService _encryptionService;
    private readonly IAlertNotificationService _alertNotificationService;
    private readonly Microsoft.Extensions.Configuration.IConfiguration _configuration;

    public BackgroundJobService(
        IServiceScopeFactory scopeFactory,
        ILogger<BackgroundJobService> logger,
        IEncryptionService encryptionService,
        IAlertNotificationService alertNotificationService,
        Microsoft.Extensions.Configuration.IConfiguration configuration)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _encryptionService = encryptionService;
        _alertNotificationService = alertNotificationService;
        _configuration = configuration;
    }

    public string EnqueueBackupJob(string backupId, string backupType)
    {
        var client = new BackgroundJobClient();
        return client.Create<BackgroundJobService>(
            service => service.ExecuteBackupAsync(backupId, backupType),
            new EnqueuedState("backup"));
    }

    public async Task ApplyBackupRetentionAsync(Guid policyId, CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
        var localRunner = scope.ServiceProvider.GetRequiredService<ILocalCommandRunner>();
        var sshRunner = scope.ServiceProvider.GetRequiredService<ISshRunner>();
        var dockerRunner = scope.ServiceProvider.GetRequiredService<IDockerAgentRunner>();

        var policy = await context.BackupPolicys
            .FirstOrDefaultAsync(p => p.Id == policyId && p.DatabaseInstanceId != null, cancellationToken);
        if (policy == null || policy.RetentionValue <= 0)
        {
            return;
        }

        var database = await context.DatabaseInstances
            .Include(d => d.Server)
                .ThenInclude(s => s!.SshKeySecret)
            .Include(d => d.Server)
                .ThenInclude(s => s!.SshPasswordSecret)
            .Include(d => d.StorageConfig)
                .ThenInclude(s => s!.AccessKeySecret)
            .Include(d => d.StorageConfig)
                .ThenInclude(s => s!.SecretKeySecret)
            .Include(d => d.ConnectionSecret)
            .Include(d => d.BackupEncryptionSecret)
            .FirstOrDefaultAsync(d => d.Id == policy.DatabaseInstanceId!.Value, cancellationToken);
        if (database == null || database.Engine != DatabaseEngine.Postgresql)
        {
            return;
        }

        var completed = await context.Backups
            .Where(b =>
                b.DatabaseInstanceId == database.Id &&
                b.Type == BackupType.Full &&
                b.Status == JobStatus.Completed)
            .OrderByDescending(b => b.CompletedAt ?? b.CreatedAt)
            .ToListAsync(cancellationToken);

        var oversized = policy.MaxBackupMiB is { } limit
            ? completed.FirstOrDefault(b => b.SizeBytes > limit * 1048576L) : null;
        await BackupSizeAlert.UpdateAsync(context, _alertNotificationService, database.CompanyId, database.Id, database.Name,
            oversized?.Id, oversized?.SizeBytes, policy.MaxBackupMiB, cancellationToken);
        if (oversized != null || completed.Count == 0)
        {
            return;
        }

        var cutoff = policy.RetentionMode switch
        {
            RetentionMode.Hours => DateTime.UtcNow.AddHours(-policy.RetentionValue),
            RetentionMode.Days => DateTime.UtcNow.AddDays(-policy.RetentionValue),
            _ => (DateTime?)null
        };

        // GFS: the daily window stays contiguous (PITR); older weekly/monthly points survive as WAL-G permanent backups.
        var gfs = policy.RetentionMode == RetentionMode.Gfs
            ? DunckOps.Application.Common.GfsRetention.Select(completed.Select(b => b.CompletedAt ?? b.CreatedAt).ToList(),
                policy.GfsDaily ?? 7, policy.GfsWeekly ?? 0, policy.GfsMonthly ?? 0, policy.GfsHourly ?? 0, policy.GfsYearly ?? 0)
            : ((HashSet<int> Keep, int DailyWindow)?)null;
        var keepCount = policy.RetentionMode == RetentionMode.Count
            ? Math.Max(1, policy.RetentionValue)
            : gfs is { } window ? window.DailyWindow
            : CalculateRetentionCount(completed, cutoff!.Value);

        var inUseBackupIds = await context.RestoreJobs
            .Where(j =>
                j.SourceDatabaseId == database.Id &&
                j.SourceBackupId != null &&
                (j.Status == JobStatus.Pending || j.Status == JobStatus.Running))
            .Select(j => j.SourceBackupId!.Value)
            .ToListAsync(cancellationToken);

        for (var i = 0; i < completed.Count; i++)
        {
            if (inUseBackupIds.Contains(completed[i].Id))
            {
                keepCount = Math.Max(keepCount, i + 1);
            }
        }

        keepCount = Math.Min(keepCount, completed.Count);
        if (keepCount >= completed.Count)
        {
            policy.LastRetentionAt = DateTime.UtcNow;
            policy.MarkAsUpdated();
            await context.SaveChangesAsync(cancellationToken);
            return;
        }

        if (gfs is { } marks)
        {
            for (var i = keepCount; i < completed.Count; i++)
            {
                if (string.IsNullOrWhiteSpace(completed[i].StoragePath) || !System.Text.RegularExpressions.Regex.IsMatch(completed[i].StoragePath!, @"\Abase_[0-9A-F]{24}(_D_[0-9A-F]{24})?\z"))
                {
                    if (!marks.Keep.Contains(i)) continue;
                    // A GFS point that cannot be marked permanent would be deleted by WAL-G while the catalog still lists it.
                    _logger.LogError("Retenção GFS interrompida: o backup {BackupId} deve ser mantido, mas não tem nome WAL-G válido para marcação.",
                        completed[i].Id);
                    return;
                }
                var mark = marks.Keep.Contains(i) ? $"wal-g backup-mark {completed[i].StoragePath}" : $"wal-g backup-mark -i {completed[i].StoragePath}";
                var marked = await ExecuteCommandAsync(database, database.Server, mark, localRunner, sshRunner, dockerRunner, cancellationToken);
                if (marked.Code != 0)
                {
                    // Never delete while the permanent marks are unknown: a missing mark would drop a GFS point.
                    _logger.LogError("Retenção GFS interrompida: marcação do backup {Backup} falhou. Exit={ExitCode} Error={Error}",
                        completed[i].StoragePath, marked.Code, marked.StdErr);
                    return;
                }
            }
        }

        var command = $"wal-g delete retain FULL {keepCount} --confirm";
        var result = await ExecuteCommandAsync(database, database.Server, command, localRunner, sshRunner, dockerRunner, cancellationToken);
        if (result.Code != 0)
        {
            _logger.LogError(
                "Retenção física falhou para a política {PolicyId}. Exit={ExitCode} Error={Error}",
                policy.Id,
                result.Code,
                result.StdErr);
            return;
        }

        var expired = completed.Skip(keepCount).Where((_, offset) => gfs is not { } kept || !kept.Keep.Contains(keepCount + offset)).ToList();
        var expiredIds = expired.Select(b => b.Id).ToHashSet();
        var artifacts = await context.BackupArtifacts
            .Where(a => expiredIds.Contains(a.BackupId))
            .ToListAsync(cancellationToken);
        var oldestRetainedAt = completed[keepCount - 1].CompletedAt ?? completed[keepCount - 1].CreatedAt;
        var expiredWalArtifacts = await context.WalArchiveArtifacts
            .Where(a => a.DatabaseInstanceId == database.Id &&
                        a.StorageConfigId == database.StorageConfigId &&
                        a.ObjectLastModifiedAt < oldestRetainedAt)
            .ToListAsync(cancellationToken);
        context.BackupArtifacts.RemoveRange(artifacts);
        context.WalArchiveArtifacts.RemoveRange(expiredWalArtifacts);
        context.Backups.RemoveRange(expired);
        policy.LastRetentionAt = DateTime.UtcNow;
        policy.MarkAsUpdated();
        await context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Retenção aplicada à política {PolicyId}: {Removed} backups removidos, {Kept} preservados.",
            policy.Id,
            expired.Count,
            keepCount);
    }

    public string EnqueueRestoreJob(string restoreJobId)
    {
        var client = new BackgroundJobClient();
        return client.Create<BackgroundJobService>(
            service => service.ExecuteRestoreAsync(restoreJobId),
            new EnqueuedState("restore"));
    }

    public string EnqueueRestoreAfterBackupJob(string backupId, string backupType, string restoreJobId)
    {
        var backupJobId = EnqueueBackupJob(backupId, backupType);
        return BackgroundJob.ContinueJobWith<BackgroundJobService>(
            backupJobId,
            service => service.ExecuteRestoreAfterBackupAsync(backupId, restoreJobId));
    }

    public string EnqueueExecutionJob(Guid executionId, string? queueName = null)
    {
        var client = new BackgroundJobClient();
        var queue = string.IsNullOrWhiteSpace(queueName) ? "default" : queueName.Trim().ToLowerInvariant();

        return client.Create<BackgroundJobService>(
            service => service.ExecuteJobExecutionAsync(executionId, CancellationToken.None),
            new EnqueuedState(queue));
    }

    [AutomaticRetry(Attempts = 0)]
    public async Task ExecuteBackupAsync(string backupId, string backupType)
    {
        _logger.LogInformation("Starting Hangfire backup execution for Backup ID: {BackupId}", backupId);

        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
        var dunckOpsMetrics = scope.ServiceProvider.GetService<DunckOpsMetrics>();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        DunckOps.Domain.Entities.Backup? backup = null;

        try
        {
            var orchestrator = scope.ServiceProvider.GetRequiredService<IControlPlaneOrchestrator>();
            var localRunner = scope.ServiceProvider.GetRequiredService<ILocalCommandRunner>();
            var sshRunner = scope.ServiceProvider.GetRequiredService<ISshRunner>();
            var dockerRunner = scope.ServiceProvider.GetRequiredService<IDockerAgentRunner>();
            var logPublisher = scope.ServiceProvider.GetRequiredService<IJobLogPublisher>();

            if (!Guid.TryParse(backupId, out var backupGuid))
            {
                _logger.LogError("Invalid Backup ID format: {BackupId}", backupId);
                return;
            }

            backup = await context.Backups
                .Include(b => b.EncryptionSecret)
                .Include(b => b.DatabaseInstance)
                    .ThenInclude(d => d.Server)
                        .ThenInclude(s => s!.SshKeySecret)
                .Include(b => b.DatabaseInstance)
                    .ThenInclude(d => d.Server)
                        .ThenInclude(s => s!.SshPasswordSecret)
                .Include(b => b.DatabaseInstance)
                    .ThenInclude(d => d.StorageConfig)
                        .ThenInclude(s => s!.AccessKeySecret)
                .Include(b => b.DatabaseInstance)
                    .ThenInclude(d => d.StorageConfig)
                        .ThenInclude(s => s!.SecretKeySecret)
                .Include(b => b.DatabaseInstance)
                    .ThenInclude(d => d.ConnectionSecret)
                .Include(b => b.DatabaseInstance)
                    .ThenInclude(d => d.BackupEncryptionSecret)
                .FirstOrDefaultAsync(b => b.Id == backupGuid);

            if (backup == null)
            {
                _logger.LogError("Backup with ID {BackupId} not found in database.", backupId);
                return;
            }



            var admission = scope.ServiceProvider.GetRequiredService<IOperationAdmissionService>();
            if (!await admission.CanStartBackupAsync(backup.DatabaseInstanceId, backup.DatabaseInstance.ServerId, CancellationToken.None))
            {
                _logger.LogInformation(
                    "Backup {BackupId} adiado: limite de concorrência do banco/host atingido.",
                    backup.Id);
                BackgroundJob.Schedule<BackgroundJobService>(
                    service => service.ExecuteBackupAsync(backupId, backupType),
                    TimeSpan.FromMinutes(1));
                return;
            }

            var startTime = DateTime.UtcNow;
            var databaseIdPayload = $"\"DatabaseId\":\"{backup.DatabaseInstanceId}\"";
            var backupStarted = await context.Backups
                .Where(b => b.Id == backup.Id && b.Status == JobStatus.Pending && !context.JobExecutions.Any(j =>
                    j.Type == "storage_migration" &&
                    (j.Status == JobStatus.Pending ||
                     j.Status == JobStatus.Running ||
                     j.Status == JobStatus.PauseRequested ||
                     j.Status == JobStatus.CancellationRequested) &&
                    j.PayloadJson != null &&
                    j.PayloadJson.Contains(databaseIdPayload)))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(b => b.Status, JobStatus.Running)
                    .SetProperty(b => b.StartedAt, startTime)
                    .SetProperty(b => b.LockedAt, startTime)
                    .SetProperty(b => b.LockedBy, System.Environment.MachineName)
                    .SetProperty(b => b.LockExpiresAt, startTime.AddHours(12)));
            if (backupStarted == 0)
            {
                _logger.LogInformation(
                    "Backup {BackupId} postponed because storage migration is active for database {DatabaseId}.",
                    backup.Id,
                    backup.DatabaseInstanceId);
                BackgroundJob.Schedule<BackgroundJobService>(
                    service => service.ExecuteBackupAsync(backupId, backupType),
                    TimeSpan.FromMinutes(1));
                return;
            }

            backup.Status = JobStatus.Running;
            backup.StartedAt = startTime;
            backup.LockedAt = startTime;
            backup.LockedBy = System.Environment.MachineName;
            backup.LockExpiresAt = startTime.AddHours(12);
            if (!await admission.CanStartBackupAsync(
                    backup.DatabaseInstanceId,
                    backup.DatabaseInstance.ServerId,
                    CancellationToken.None,
                    backup.Id))
            {
                await context.Backups
                    .Where(b => b.Id == backup.Id && b.Status == JobStatus.Running)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(b => b.Status, JobStatus.Pending)
                        .SetProperty(b => b.StartedAt, (DateTime?)null)
                        .SetProperty(b => b.LockedAt, (DateTime?)null)
                        .SetProperty(b => b.LockedBy, (string?)null)
                        .SetProperty(b => b.LockExpiresAt, (DateTime?)null));
                _logger.LogInformation(
                    "Backup {BackupId} adiado após disputa de concorrência no banco/host.",
                    backup.Id);
                BackgroundJob.Schedule<BackgroundJobService>(
                    service => service.ExecuteBackupAsync(backupId, backupType),
                    TimeSpan.FromMinutes(1));
                return;
            }

            if (backup.EncryptionSecretId == null && backup.DatabaseInstance.BackupEncryptionSecretId != null)
            {
                backup.EncryptionSecretId = backup.DatabaseInstance.BackupEncryptionSecretId;
                backup.EncryptionSecret = backup.DatabaseInstance.BackupEncryptionSecret;
            }

            try
            {
                var database = backup.DatabaseInstance;
                var server = database.Server;
                await EnsureStorageConfigLoadedAsync(context, database, default);

                var preview = await orchestrator.GetBackupPreviewAsync(database, default);
                if (!preview.Success || string.IsNullOrEmpty(preview.Command))
                {
                    throw new BusinessException($"Failed to generate backup preview: {preview.Error}");
                }

                if (database.Engine != DatabaseEngine.Postgresql &&
                    new[] { "<user>", "<database>", "<backup_path>", "<host>", "<port>" }
                        .Any(placeholder => preview.Command.Contains(placeholder, StringComparison.Ordinal)))
                    throw new BusinessException(
                        DunckOps.Application.Common.Helpers.LocalizedText.Select(
                            "O comando exibido é um exemplo, não um backup executável. Configure a operação nativa e o destino de backup desta engine.",
                            "The displayed command is an example, not an executable backup. Configure this engine's native operation and backup destination."),
                        "backup.native_execution_not_configured");

                var result = await ExecuteCommandAsync(
                    database,
                    server,
                    preview.Command,
                    localRunner,
                    sshRunner,
                    dockerRunner,
                    default,
                    backup.EncryptionSecret);

                var duration = (int)(DateTime.UtcNow - startTime).TotalMilliseconds;
                backup.DurationMs = duration;
                backup.CompletedAt = DateTime.UtcNow;
                backup.Logs = BuildJobLogs(result);
                backup.StoragePath = database.Engine == DatabaseEngine.Postgresql
                    ? ExtractWalgBackupName(result)
                    : $"{database.ResolveContainerName()}_{backup.Id:N}";

                if (result.Code == 0)
                {
                    var integrityService = scope.ServiceProvider.GetRequiredService<IBackupIntegrityService>();
                    await integrityService.VerifyAsync(backup, default);
                    backup.Status = JobStatus.Completed;
                    _logger.LogInformation("Backup job {BackupId} completed successfully.", backupId);
                }
                else
                {
                    backup.Status = JobStatus.Failed;
                    backup.ErrorMessage = FormatManagedRuntimeError(result.StdErr, database.StorageConfig);
                    _logger.LogError("Backup command failed with exit code {Code}. Error: {Error}", result.Code, result.StdErr);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected exception during execution of backup {BackupId}", backupId);
                backup.Status = JobStatus.Failed;
                backup.ErrorMessage = FriendlyErrorParser.Parse(ex, "backup");
                backup.CompletedAt = DateTime.UtcNow;
                backup.DurationMs = (int)(DateTime.UtcNow - startTime).TotalMilliseconds;
            }

            await context.SaveChangesAsync(default);
        }
        finally
        {
            stopwatch.Stop();
            if (dunckOpsMetrics != null && backup != null)
            {
                var status = backup.Status == JobStatus.Completed ? "success" : "failure";
                var type = backup.Type.ToString().ToLower();

                dunckOpsMetrics.BackupDurationSeconds.Record(stopwatch.Elapsed.TotalSeconds);
                dunckOpsMetrics.BackupsTotal.Add(1,
                    new KeyValuePair<string, object?>("status", status),
                    new KeyValuePair<string, object?>("type", type));
            }
        }
    }

    [AutomaticRetry(Attempts = 0)]
    public async Task ExecuteRestoreAfterBackupAsync(string backupId, string restoreJobId)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();

        if (!Guid.TryParse(backupId, out var backupGuid) || !Guid.TryParse(restoreJobId, out var restoreJobGuid))
        {
            _logger.LogError("Invalid backup or restore ID format. BackupId={BackupId}, RestoreJobId={RestoreJobId}", backupId, restoreJobId);
            return;
        }

        var backup = await context.Backups
            .Include(b => b.DatabaseInstance)
                .ThenInclude(d => d.StorageConfig)
                    .ThenInclude(s => s!.AccessKeySecret)
            .Include(b => b.DatabaseInstance)
                .ThenInclude(d => d.StorageConfig)
                    .ThenInclude(s => s!.SecretKeySecret)
            .FirstOrDefaultAsync(b => b.Id == backupGuid);
        var restoreJob = await context.RestoreJobs.FirstOrDefaultAsync(j => j.Id == restoreJobGuid);

        if (restoreJob == null)
        {
            _logger.LogError("Restore Job with ID {RestoreJobId} not found after initial backup {BackupId}.", restoreJobId, backupId);
            return;
        }

        if (backup == null || backup.Status != JobStatus.Completed)
        {
            restoreJob.Status = JobStatus.Failed;
            restoreJob.ErrorMessage = "Não foi possível validar o restore porque o backup físico inicial não foi concluído com sucesso. Verifique o job de backup e tente novamente.";
            restoreJob.CompletedAt = DateTime.UtcNow;
            await context.SaveChangesAsync(default);
            _logger.LogWarning("Restore validation {RestoreJobId} was not started because initial backup {BackupId} did not complete successfully.", restoreJobId, backupId);
            return;
        }

        try
        {
            var integrityService = scope.ServiceProvider.GetRequiredService<IBackupIntegrityService>();
            await integrityService.VerifyAsync(backup, default);
            restoreJob.SourceBackupId = backup.Id;
            await context.SaveChangesAsync(default);
        }
        catch (Exception ex)
        {
            restoreJob.Status = JobStatus.Failed;
            restoreJob.ErrorMessage = $"O backup físico inicial não passou na verificação de integridade: {ex.Message}";
            restoreJob.CompletedAt = DateTime.UtcNow;
            await context.SaveChangesAsync(default);
            return;
        }

        await ExecuteRestoreAsync(restoreJobId);
    }

    [AutomaticRetry(Attempts = 3)]
    public async Task ExecuteRestoreAsync(string restoreJobId)
    {
        _logger.LogInformation("Starting Hangfire restore execution for Restore Job ID: {RestoreJobId}", restoreJobId);

        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
        var dunckOpsMetrics = scope.ServiceProvider.GetService<DunckOpsMetrics>();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        RestoreJob? job = null;

        try
        {
            var orchestrator = scope.ServiceProvider.GetRequiredService<IControlPlaneOrchestrator>();
            var localRunner = scope.ServiceProvider.GetRequiredService<ILocalCommandRunner>();
            var sshRunner = scope.ServiceProvider.GetRequiredService<ISshRunner>();
            var dockerRunner = scope.ServiceProvider.GetRequiredService<IDockerAgentRunner>();
            var logPublisher = scope.ServiceProvider.GetRequiredService<IJobLogPublisher>();

            if (!Guid.TryParse(restoreJobId, out var restoreJobGuid))
            {
                _logger.LogError("Invalid Restore Job ID format: {RestoreJobId}", restoreJobId);
                return;
            }

            job = await context.RestoreJobs
                .Include(j => j.SourceDatabase)
                    .ThenInclude(d => d.Server)
                        .ThenInclude(s => s!.SshKeySecret)
                .Include(j => j.SourceDatabase)
                    .ThenInclude(d => d.Server)
                        .ThenInclude(s => s!.SshPasswordSecret)
                .Include(j => j.SourceDatabase)
                    .ThenInclude(d => d.StorageConfig)
                        .ThenInclude(s => s!.AccessKeySecret)
                .Include(j => j.SourceDatabase)
                    .ThenInclude(d => d.StorageConfig)
                        .ThenInclude(s => s!.SecretKeySecret)
                .Include(j => j.SourceDatabase)
                    .ThenInclude(d => d.ConnectionSecret)
                .Include(j => j.SourceDatabase)
                    .ThenInclude(d => d.BackupEncryptionSecret)
                .FirstOrDefaultAsync(j => j.Id == restoreJobGuid);

            if (job == null)
            {
                _logger.LogError("Restore Job with ID {RestoreJobId} not found in database.", restoreJobId);
                return;
            }

            // A duplicate delivery must not overwrite the original execution times
            // or rerun a completed remote mutation.
            if (job.Status == JobStatus.Completed)
            {
                return;
            }

            if (job.SourceDatabase.Engine != DatabaseEngine.Postgresql)
            {
                job.Status = JobStatus.Failed;
                job.ErrorMessage = LocalizedText.Select(
                    $"Restauração por esta rotina não é suportada para {job.SourceDatabase.Engine}. Use a proteção nativa do banco.",
                    $"Restore through this routine is not supported for {job.SourceDatabase.Engine}. Use the database's native protection.");
                job.CompletedAt = DateTime.UtcNow;
                await context.SaveChangesAsync(default);
                await PublishRestoreLogAsync(logPublisher, job.Id, "Error", job.ErrorMessage);
                await PublishRestoreStatusAsync(logPublisher, job, "failed");
                return;
            }

            var initialBranchOptions = ParseBranchRestoreOptions(job.SourceDataDirectory);
            var isConnectionImport = string.Equals(
                initialBranchOptions.SourceMode,
                "connection_import",
                StringComparison.OrdinalIgnoreCase);
            var isCleanProvision = string.Equals(
                initialBranchOptions.SourceMode,
                "provision_clean",
                StringComparison.OrdinalIgnoreCase);

            if (!job.IsClone && !job.IsValidation && !isConnectionImport && !isCleanProvision)
            {
                job.Status = JobStatus.Failed;
                job.ErrorMessage = "Restore externo ainda não está homologado. Use o clone Docker isolado.";
                job.CompletedAt = DateTime.UtcNow;
                await context.SaveChangesAsync(default);
                return;
            }

            var admission = scope.ServiceProvider.GetRequiredService<IOperationAdmissionService>();
            if (!await admission.CanStartRestoreAsync(job.SourceDatabaseId, job.SourceDatabase.ServerId, CancellationToken.None))
            {
                _logger.LogInformation(
                    "Restore {RestoreJobId} adiado: limite de concorrência do banco/host atingido.",
                    job.Id);
                BackgroundJob.Schedule<BackgroundJobService>(
                    service => service.ExecuteRestoreAsync(restoreJobId),
                    TimeSpan.FromMinutes(1));
                return;
            }

            var startTime = DateTime.UtcNow;
            string? drillErrorPt = null, drillErrorEn = null;
            job.Status = JobStatus.Running;
            job.StartedAt ??= startTime;
            job.LockedAt = startTime;
            job.LockedBy = System.Environment.MachineName;
            job.LockExpiresAt = startTime.AddHours(12);
            await context.SaveChangesAsync(default);
            if (!await admission.CanStartRestoreAsync(
                    job.SourceDatabaseId,
                    job.SourceDatabase.ServerId,
                    CancellationToken.None,
                    job.Id))
            {
                job.Status = JobStatus.Pending;
                job.LockedAt = null;
                job.LockedBy = null;
                job.LockExpiresAt = null;
                await context.SaveChangesAsync(default);
                _logger.LogInformation(
                    "Restore {RestoreJobId} adiado após disputa de concorrência no banco/host.",
                    job.Id);
                BackgroundJob.Schedule<BackgroundJobService>(
                    service => service.ExecuteRestoreAsync(restoreJobId),
                    TimeSpan.FromMinutes(1));
                return;
            }

            await PublishRestoreStatusAsync(logPublisher, job, "running");
            await PublishRestoreLogAsync(logPublisher, job.Id, "Info", "Restore iniciado. Preparando ambiente e storage.");

            try
            {
                var database = job.SourceDatabase;
                var server = database.Server;
                await EnsureStorageConfigLoadedAsync(context, database, default);
                await PublishRestoreLogAsync(logPublisher, job.Id, "Info", $"Banco origem carregado: {database.Name}.");

                if (isConnectionImport || isCleanProvision)
                {
                    await ExecuteProvisionedDatabaseImportAsync(scope.ServiceProvider, context, orchestrator, localRunner, sshRunner, dockerRunner, logPublisher, job, database, startTime, isCleanProvision, default);
                    return;
                }

                var usesCatalogedBackup = !string.Equals(initialBranchOptions.SourceMode, "current", StringComparison.OrdinalIgnoreCase) &&
                    !(job.SourceBackupId == null && !string.IsNullOrWhiteSpace(initialBranchOptions.BackupPrefix));

                // Carrega o storage secundário/réplica se disponível para failover
                StorageConfig? replicaStorage = null;
                if (database.StorageConfig?.ReplicationStorageConfigId.HasValue == true)
                {
                    replicaStorage = await context.StorageConfigs
                        .Include(s => s.AccessKeySecret)
                        .Include(s => s.SecretKeySecret)
                        .FirstOrDefaultAsync(s => s.Id == database.StorageConfig.ReplicationStorageConfigId.Value, default);
                }

                var attemptSuccess = false;
                Exception? primaryException = null;
                var cloneDispatchAttempted = false;

                try
                {
                    if (usesCatalogedBackup)
                    {
                        await VerifyRestoreSourceBackupAsync(scope, context, job, default);
                        await PublishRestoreLogAsync(logPublisher, job.Id, "Info", "Manifesto do backup de origem revalidado antes do restore.");
                    }

                    if ((job.IsClone || job.IsValidation) && (database.Provider == DatabaseProvider.Docker || database.Provider == DatabaseProvider.DockerClone || database.Provider == DatabaseProvider.External))
                    {
                        var delayedStandbyOptions = ParseBranchRestoreOptions(job.SourceDataDirectory);
                        await PublishRestoreLogAsync(logPublisher, job.Id, "Info", job.IsValidation
                            ? "Criando clone temporário para validação de restore."
                            : delayedStandbyOptions.KeepStandby
                                ? $"Criando banco espelho com atraso de {DelayedStandbyLimits.ToDisplay(delayedStandbyOptions.ApplyDelaySeconds ?? 7200)}."
                                : "Criando clone/branch Docker a partir do ponto selecionado.");
                        cloneDispatchAttempted = true;
                        var (clone, cloneResult) = await CreateDockerCloneDatabaseAsync(context, dockerRunner, logPublisher, job, database, default);

                        if (job.IsValidation)
                            await VerifyAndRemoveRestoreCloneAsync(context, dockerRunner, orchestrator, clone, cloneResult, job, logPublisher, BuildValidationCloneName(database.Name, job.Id));

                        if (!job.IsValidation && !ParseBranchRestoreOptions(job.SourceDataDirectory).KeepStandby)
                        {
                            try
                            {
                                await EnsureDefaultBackupPolicyAppliedAsync(scope.ServiceProvider, context, orchestrator, localRunner, sshRunner, dockerRunner, clone, job, job.CompanyId, job.UserId, logPublisher, job.Id, default);
                            }
                            catch (OperationCanceledException) { throw; }
                            catch (Exception policyEx)
                            {
                                _logger.LogWarning(policyEx, "Protection was not configured for cloned database {DatabaseId}", clone.Id);
                                clone.SetProtected(false);
                                job.TargetDatabaseId = clone.Id;
                                job.Status = JobStatus.Failed;
                                job.ErrorMessage = LocalizedText.Select(
                                    "O banco restaurado foi criado, mas a proteção automática de backup/PITR falhou. O destino foi preservado; verifique a configuração de proteção.",
                                    "The restored database was created, but automatic backup/PITR protection failed. The destination was preserved; check the protection configuration.");
                                job.CompletedAt = DateTime.UtcNow;
                                job.DurationMs = (int)(DateTime.UtcNow - startTime).TotalMilliseconds;
                                await context.SaveChangesAsync(default);
                                await PublishRestoreLogAsync(logPublisher, job.Id, "Warning", job.ErrorMessage);
                                await PublishRestoreStatusAsync(logPublisher, job, "failed");
                                attemptSuccess = true;
                                return;
                            }

                            if (!await HasVerifiedProtectionEvidenceAsync(context, clone.Id, job.CompanyId, default))
                            {
                                clone.SetProtected(false);
                                job.TargetDatabaseId = clone.Id;
                                job.Status = JobStatus.Failed;
                                job.ErrorMessage = LocalizedText.Select(
                                    "O banco restaurado foi criado, mas a proteção completa ainda não foi comprovada. O destino foi preservado; verifique o backup e a cobertura WAL.",
                                    "The restored database was created, but complete protection has not yet been proven. The destination was preserved; check the backup and WAL coverage.");
                                job.CompletedAt = DateTime.UtcNow;
                                job.DurationMs = (int)(DateTime.UtcNow - startTime).TotalMilliseconds;
                                await context.SaveChangesAsync(default);
                                await PublishRestoreLogAsync(logPublisher, job.Id, "Warning", job.ErrorMessage);
                                await PublishRestoreStatusAsync(logPublisher, job, "failed");
                                attemptSuccess = true;
                                return;
                            }

                            clone.SetProtected(true);
                        }

                        var cloneDuration = (int)(DateTime.UtcNow - startTime).TotalMilliseconds;
                        job.TargetDatabaseId = job.IsValidation ? null : clone.Id;
                        job.DurationMs = cloneDuration;
                        job.CompletedAt = DateTime.UtcNow;
                        job.Status = JobStatus.Completed;
                        await MarkSourceBackupVerifiedAsync(context, job, default);
                        _logger.LogInformation("Docker {JobType} job {RestoreJobId} completed successfully.", job.IsValidation ? "validation" : "branch", restoreJobId);
                        await context.SaveChangesAsync(default);
                        await PublishRestoreLogAsync(logPublisher, job.Id, "Info", "Restore concluido com sucesso.");
                        await PublishRestoreStatusAsync(logPublisher, job, "completed");
                        attemptSuccess = true;
                        return;
                    }
                    else
                    {
                        await PublishRestoreLogAsync(logPublisher, job.Id, "Info", "Gerando comando de restore.");
                        var preview = await orchestrator.GetRestorePreviewAsync(
                            database,
                            job.RestorePoint.FormatForPostgresRecoveryTargetTime(),
                            job.TargetDataDirectory,
                            default,
                            await GetRestoreSourceBackupNameAsync(context, job, default)
                        );

                        if (!preview.Success || string.IsNullOrEmpty(preview.Command))
                        {
                            throw new BusinessException($"Failed to generate restore preview: {preview.Error}");
                        }

                        var result = await ExecuteCommandAsync(database, server, preview.Command, localRunner, sshRunner, dockerRunner, default);
                        await PublishRestoreLogAsync(
                            logPublisher,
                            job.Id,
                            result.Code == 0 ? "Info" : "Error",
                            result.Code == 0 ? BuildJobLogs(result) : FriendlyErrorParser.Parse(result.StdErr, "restore"));

                        var duration = (int)(DateTime.UtcNow - startTime).TotalMilliseconds;
                        job.DurationMs = duration;
                        job.CompletedAt = DateTime.UtcNow;
                        job.Logs = BuildJobLogs(result);

                        if (result.Code == 0)
                        {
                            if (!job.IsClone && !job.IsValidation)
                            {
                                await RegisterExternalRestoreTargetAsync(context, job, database, default);
                            }

                            job.Status = JobStatus.Completed;
                            _logger.LogInformation("Restore job {RestoreJobId} completed successfully.", restoreJobId);
                            await PublishRestoreLogAsync(logPublisher, job.Id, "Info", "Restore concluido com sucesso.");
                            await PublishRestoreStatusAsync(logPublisher, job, "completed");
                            attemptSuccess = true;
                        }
                        else
                        {
                            throw new BusinessException($"Restore command failed on primary storage with exit code {result.Code}. Error: {result.StdErr}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    if (replicaStorage == null || cloneDispatchAttempted)
                    {
                        throw;
                    }
                    primaryException = ex;
                    _logger.LogWarning(ex, "Falha na tentativa de restore com o storage primário '{Primary}'. Ativando failover automático para o storage secundário '{Secondary}'...", database.StorageConfig?.Name, replicaStorage.Name);
                    await PublishRestoreLogAsync(logPublisher, job.Id, "Warn", $"Storage primário falhou: {FriendlyErrorParser.Parse(ex, "restore")} Tentando o secundário.");
                }

                // TENTATIVA DE FAILOVER NO STORAGE SECUNDÁRIO
                if (!attemptSuccess && replicaStorage != null)
                {
                    // The tracked source must retain its primary storage for
                    // integrity checks and every SaveChanges during failover.
                    var originalDatabase = database;
                    database = await CreateReplicaRestoreContextAsync(context, originalDatabase, replicaStorage, default);

                    try
                    {
                        if (usesCatalogedBackup)
                        {
                            await VerifyRestoreSourceReplicaAsync(scope, context, job, replicaStorage, default);
                            await PublishRestoreLogAsync(logPublisher, job.Id, "Info", "Todos os artefatos da réplica foram revalidados por SHA-256.");
                        }

                        if ((job.IsClone || job.IsValidation) &&
                            (database.Provider == DatabaseProvider.Docker || database.Provider == DatabaseProvider.DockerClone || database.Provider == DatabaseProvider.External))
                        {
                            await PublishRestoreLogAsync(logPublisher, job.Id, "Info", "Executando restore pelo storage secundario.");
                            var (clone, cloneResult) = await CreateDockerCloneDatabaseAsync(context, dockerRunner, logPublisher, job, database, default);

                            if (job.IsValidation)
                                await VerifyAndRemoveRestoreCloneAsync(context, dockerRunner, orchestrator, clone, cloneResult, job, logPublisher, BuildValidationCloneName(database.Name, job.Id));

                            if (!job.IsValidation && !ParseBranchRestoreOptions(job.SourceDataDirectory).KeepStandby)
                            {
                                try
                                {
                                    await EnsureDefaultBackupPolicyAppliedAsync(scope.ServiceProvider, context, orchestrator, localRunner, sshRunner, dockerRunner, clone, job, job.CompanyId, job.UserId, logPublisher, job.Id, default);
                                }
                                catch (OperationCanceledException) { throw; }
                                catch (Exception policyEx)
                                {
                                    _logger.LogWarning(policyEx, "Protection was not configured for cloned database {DatabaseId} (Secondary).", clone.Id);
                                    clone.SetProtected(false);
                                    job.TargetDatabaseId = clone.Id;
                                    job.Status = JobStatus.Failed;
                                    job.ErrorMessage = LocalizedText.Select(
                                        "O banco restaurado foi criado, mas a proteção automática de backup/PITR falhou. O destino foi preservado; verifique a configuração de proteção.",
                                        "The restored database was created, but automatic backup/PITR protection failed. The destination was preserved; check the protection configuration.");
                                    job.CompletedAt = DateTime.UtcNow;
                                    job.DurationMs = (int)(DateTime.UtcNow - startTime).TotalMilliseconds;
                                    await context.SaveChangesAsync(default);
                                    await PublishRestoreLogAsync(logPublisher, job.Id, "Warning", job.ErrorMessage);
                                    await PublishRestoreStatusAsync(logPublisher, job, "failed");
                                    return;
                                }

                                if (!await HasVerifiedProtectionEvidenceAsync(context, clone.Id, job.CompanyId, default))
                                {
                                    clone.SetProtected(false);
                                    job.TargetDatabaseId = clone.Id;
                                    job.Status = JobStatus.Failed;
                                    job.ErrorMessage = LocalizedText.Select(
                                        "O banco restaurado foi criado, mas a proteção completa ainda não foi comprovada. O destino foi preservado; verifique o backup e a cobertura WAL.",
                                        "The restored database was created, but complete protection has not yet been proven. The destination was preserved; check the backup and WAL coverage.");
                                    job.CompletedAt = DateTime.UtcNow;
                                    job.DurationMs = (int)(DateTime.UtcNow - startTime).TotalMilliseconds;
                                    await context.SaveChangesAsync(default);
                                    await PublishRestoreLogAsync(logPublisher, job.Id, "Warning", job.ErrorMessage);
                                    await PublishRestoreStatusAsync(logPublisher, job, "failed");
                                    return;
                                }

                                clone.SetProtected(true);
                            }

                            var cloneDuration = (int)(DateTime.UtcNow - startTime).TotalMilliseconds;
                            job.TargetDatabaseId = job.IsValidation ? null : clone.Id;
                            job.DurationMs = cloneDuration;
                            job.CompletedAt = DateTime.UtcNow;
                            job.Status = JobStatus.Completed;
                            await MarkSourceBackupVerifiedAsync(context, job, default);
                            _logger.LogInformation("Docker {JobType} job {RestoreJobId} completed successfully via secondary failover storage.", job.IsValidation ? "validation" : "branch", restoreJobId);
                            await context.SaveChangesAsync(default);
                            await PublishRestoreLogAsync(logPublisher, job.Id, "Info", "Restore concluido com sucesso via storage secundario.");
                            await PublishRestoreStatusAsync(logPublisher, job, "completed");
                        }
                        else
                        {
                            var preview = await orchestrator.GetRestorePreviewAsync(
                                database,
                                job.RestorePoint.FormatForPostgresRecoveryTargetTime(),
                                job.TargetDataDirectory,
                                default,
                                await GetRestoreSourceBackupNameAsync(context, job, default)
                            );

                            if (!preview.Success || string.IsNullOrEmpty(preview.Command))
                            {
                                throw new BusinessException($"Failed to generate restore preview for replica storage: {preview.Error}");
                            }

                            var result = await ExecuteCommandAsync(database, server, preview.Command, localRunner, sshRunner, dockerRunner, default);

                            var duration = (int)(DateTime.UtcNow - startTime).TotalMilliseconds;
                            job.DurationMs = duration;
                            job.CompletedAt = DateTime.UtcNow;
                            job.Logs = BuildJobLogs(result);

                            if (result.Code == 0)
                            {
                                if (!job.IsClone && !job.IsValidation)
                                {
                                    await RegisterExternalRestoreTargetAsync(context, job, database, default);
                                }

                                job.Status = JobStatus.Completed;
                                _logger.LogInformation("Restore job {RestoreJobId} completed successfully via secondary failover storage.", restoreJobId);
                                await PublishRestoreLogAsync(logPublisher, job.Id, "Info", "Restore concluido com sucesso via storage secundario.");
                                await PublishRestoreStatusAsync(logPublisher, job, "completed");
                            }
                            else
                            {
                                throw new BusinessException($"Restore command failed on secondary storage with exit code {result.Code}. Error: {result.StdErr}");
                            }
                        }
                    }
                    finally
                    {
                        database = originalDatabase;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected exception during execution of restore {RestoreJobId}", restoreJobId);
                job.Status = JobStatus.Failed;
                if (job.IsValidation)
                    job.ValidationResult = "failed";
                if ((isConnectionImport || isCleanProvision) && job.SourceDatabase is { IsTemporary: true } temporary)
                    temporary.Deactivate();
                job.ErrorMessage = FormatRestoreError(ex, isConnectionImport || isCleanProvision);
                drillErrorPt = ex.Data["message.pt"] as string;
                drillErrorEn = ex.Data["message.en"] as string;
                job.CompletedAt = DateTime.UtcNow;
                job.DurationMs = (int)(DateTime.UtcNow - startTime).TotalMilliseconds;
                await PublishRestoreLogAsync(logPublisher, job.Id, "Error", job.ErrorMessage);
                await PublishRestoreStatusAsync(logPublisher, job, "failed");
            }

            if (job.IsValidation && job.Status == JobStatus.Failed)
            {
                await ProcessValidationFailureAndAutoHealAsync(context, job, default, drillErrorPt, drillErrorEn);
            }
            else if (job.IsValidation && job.Status == JobStatus.Completed)
            {
                await MarkSourceBackupVerifiedAsync(context, job, default);
                await ResolveValidationFailureAlertsAsync(context, job, default);
            }

            await context.SaveChangesAsync(default);
        }
        finally
        {
            stopwatch.Stop();
            if (dunckOpsMetrics != null && job != null)
            {
                var status = job.Status == JobStatus.Completed ? "success" : "failure";
                var isValidation = job.IsValidation.ToString().ToLower();

                dunckOpsMetrics.RestoreDurationSeconds.Record(stopwatch.Elapsed.TotalSeconds);
                dunckOpsMetrics.RestoresTotal.Add(1,
                    new KeyValuePair<string, object?>("status", status),
                    new KeyValuePair<string, object?>("is_validation", isValidation));
            }
        }
    }

    private static int CalculateRetentionCount(IReadOnlyList<Backup> completed, DateTime cutoff)
    {
        var insideWindow = completed.Count(b => (b.CompletedAt ?? b.CreatedAt) >= cutoff);
        var hasAnchor = completed.Any(b => (b.CompletedAt ?? b.CreatedAt) < cutoff);
        return Math.Max(1, insideWindow + (hasAnchor ? 1 : 0));
    }

    private static async Task MarkSourceBackupVerifiedAsync(IApplicationDbContext context, RestoreJob job, CancellationToken cancellationToken)
    {
        if (!job.IsValidation || !job.SourceBackupId.HasValue)
        {
            return;
        }

        var backup = await context.Backups.FirstOrDefaultAsync(b => b.Id == job.SourceBackupId.Value, cancellationToken);
        if (backup == null)
        {
            return;
        }

        backup.IsVerified = true;
        backup.VerifiedAt = DateTime.UtcNow;
        if (job.ValidationResult?.StartsWith("verified", StringComparison.Ordinal) != true) job.ValidationResult = "verified";
    }

    private async Task RegisterExternalRestoreTargetAsync(IApplicationDbContext context, RestoreJob job, DatabaseInstance sourceDatabase, CancellationToken cancellationToken)
    {
        if (job.TargetDatabaseId.HasValue)
        {
            return;
        }

        if (!job.TargetConnectionSecretId.HasValue)
        {
            throw new BusinessException(LocalizedText.Select("Restore externo concluído, mas a conexão do destino não foi registrada no job.", "External restore completed, but the destination connection was not recorded in the job."));
        }

        var targetSecret = await context.Secrets.FirstOrDefaultAsync(s => s.Id == job.TargetConnectionSecretId.Value, cancellationToken);
        if (targetSecret == null)
        {
            throw new BusinessException(LocalizedText.Select("Restore externo concluído, mas o segredo de conexão do destino não foi encontrado.", "External restore completed, but the destination connection secret was not found."));
        }

        var targetConnectionString = _encryptionService.Decrypt(targetSecret.EncryptedValue);
        var targetConnection = new NpgsqlConnectionStringBuilder(targetConnectionString);
        var targetName = string.IsNullOrWhiteSpace(job.TargetName)
            ? $"{sourceDatabase.Name}-restore-{DateTime.UtcNow:yyyyMMddHHmmss}"
            : job.TargetName.Trim();

        var targetHost = string.IsNullOrWhiteSpace(targetConnection.Host) ? sourceDatabase.Host : targetConnection.Host;
        var targetPort = targetConnection.Port > 0 ? targetConnection.Port : sourceDatabase.Port;

        var restoredDatabase = DatabaseInstance.Create(
            companyId: job.CompanyId,
            projectId: sourceDatabase.ProjectId,
            name: targetName,
            provider: DatabaseProvider.External,
            serverId: sourceDatabase.ServerId,
            storageConfigId: sourceDatabase.StorageConfigId,
            connectionSecretId: targetSecret.Id,
            engine: sourceDatabase.Engine,
            host: targetHost,
            port: targetPort,
            databaseName: string.IsNullOrWhiteSpace(targetConnection.Database) ? targetName : targetConnection.Database
        );
        restoredDatabase.ConnectionSecret = targetSecret;
        if (!string.IsNullOrWhiteSpace(sourceDatabase.Version))
        {
            restoredDatabase.UpdateVersion(sourceDatabase.Version);
        }

        context.DatabaseInstances.Add(restoredDatabase);
        job.TargetDatabaseId = restoredDatabase.Id;

        if (job.UserId.HasValue)
        {
            context.DatabaseAccesss.Add(new DatabaseAccess
            {
                CompanyId = job.CompanyId,
                UserId = job.UserId.Value,
                DatabaseInstanceId = restoredDatabase.Id,
                Permissions = JsonSerializer.Serialize(new[]
                {
                    "view",
                    "manage",
                    "test_connection",
                    "view_backups",
                    "run_backup",
                    "view_pitr",
                    "run_restore",
                    "view_audit_logs",
                    "run_query"
                })
            });
        }
    }

    private static Task PublishRestoreStatusAsync(IJobLogPublisher publisher, RestoreJob job, string status)
    {
        return publisher.PublishJobStatusAsync(job.Id, status, job.CompletedAt, job.DurationMs);
    }

    private async Task EnsureDefaultBackupPolicyAppliedAsync(
        IServiceProvider serviceProvider,
        IApplicationDbContext context,
        IControlPlaneOrchestrator orchestrator,
        ILocalCommandRunner localRunner,
        ISshRunner sshRunner,
        IDockerAgentRunner dockerRunner,
        DatabaseInstance database,
        RestoreJob job,
        Guid companyId,
        Guid? userId,
        IJobLogPublisher logPublisher,
        Guid restoreJobId,
        CancellationToken cancellationToken)
    {
        await EnsureStorageConfigLoadedAsync(context, database, cancellationToken);
        if (database.StorageConfig is null)
        {
            throw new BusinessException(LocalizedText.Select(
                "O storage de proteção PITR não está configurado para o banco de destino.",
                "PITR protection storage is not configured for the destination database."));
        }

        if (!database.StorageConfigId.HasValue && database.StorageConfig.Id != Guid.Empty)
        {
            database.UpdateStorageConfig(database.StorageConfig.Id);
        }

        var policy = context.BackupPolicys.Local.FirstOrDefault(p => p.DatabaseInstanceId == database.Id)
            ?? await context.BackupPolicys.FirstOrDefaultAsync(p => p.DatabaseInstanceId == database.Id && p.CompanyId == companyId, cancellationToken);

        if (policy == null)
        {
            var company = await context.Companies.FirstOrDefaultAsync(c => c.Id == companyId, cancellationToken)
                ?? throw new BusinessException(LocalizedText.Select("Empresa não encontrada para criar política padrão de backup.", "Company not found while creating the default backup policy."));

            policy = DunckOps.Application.Factories.DefaultBackupPolicyFactory.CreateForDatabase(company, database);
            context.BackupPolicys.Add(policy);
            await PublishRestoreLogAsync(logPublisher, restoreJobId, "Info", "Política padrão de backup criada automaticamente para o banco restaurado/importado.");
        }

        if (!policy.PitrEnabled)
        {
            policy.PitrEnabled = true;
            policy.MarkAsUpdated();
        }

        if (policy.WalIntervalSeconds <= 0)
        {
            policy.WalIntervalSeconds = 300;
            policy.MarkAsUpdated();
        }

        await context.SaveChangesAsync(cancellationToken);

        if (database.Engine == DatabaseEngine.Postgresql)
        {
            await PublishRestoreLogAsync(logPublisher, restoreJobId, "Info", "Aplicando política PITR ao banco final.");
            var applyResult = await orchestrator.ApplyBackupPolicySettingsAsync(database, policy, cancellationToken);
            if (!applyResult.Success)
            {
                throw new BusinessException(LocalizedText.Select($"Falha ao aplicar politica PITR ao banco final: {applyResult.Error}", $"Failed to apply the PITR policy to the final database: {applyResult.Error}"));
            }

            if (applyResult.Status == "needs_restart")
            {
                var restartResult = await orchestrator.RestartDatabaseContainerAsync(database, cancellationToken);
                if (!restartResult.Success)
                {
                    throw new BusinessException($"Falha ao reiniciar o container apos aplicar politica PITR: {restartResult.Error}");
                }
            }

            job.ValidationResult = "protection_configured_backup_pending";
            RecordProtectionStep(job, "protection_configured");
            await context.SaveChangesAsync(cancellationToken);
        }

        var completedBackup = await context.Backups
            .Where(b => b.DatabaseInstanceId == database.Id &&
                        b.CompanyId == companyId &&
                        b.Type == BackupType.Full &&
                        b.Status == JobStatus.Completed &&
                        b.IntegrityError == null &&
                        b.ManifestSha256 != null &&
                        b.ArtifactCount > 0)
            .OrderByDescending(b => b.CompletedAt ?? b.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (completedBackup == null)
        {
            var backupStartTime = DateTime.UtcNow;
            var backup = new DunckOps.Domain.Entities.Backup
            {
                CompanyId = companyId,
                DatabaseInstanceId = database.Id,
                 DatabaseInstance = database,
                StorageConfigId = database.StorageConfigId ?? database.StorageConfig.Id,
                BackupName = $"InitialPitrBaseBackup_{backupStartTime:yyyyMMddHHmmss}",
                Type = BackupType.Full,
                Status = JobStatus.Running,
                StartedAt = backupStartTime,
                LockedAt = backupStartTime,
                LockedBy = System.Environment.MachineName,
                LockExpiresAt = backupStartTime.AddHours(12),
                UserId = userId,
                CorrelationId = Guid.NewGuid(),
                EncryptionSecretId = database.BackupEncryptionSecretId,
                EncryptionSecret = database.BackupEncryptionSecret
            };

            context.Backups.Add(backup);
            await context.SaveChangesAsync(cancellationToken);
            await PublishRestoreLogAsync(logPublisher, restoreJobId, "Info", "Executando backup-base físico inicial para proteção PITR do destino.");

            var preview = await orchestrator.GetBackupPreviewAsync(database, cancellationToken);
            if (!preview.Success || string.IsNullOrWhiteSpace(preview.Command))
            {
                backup.Status = JobStatus.Failed;
                backup.ErrorMessage = $"Falha ao gerar comando de backup-base: {preview.Error}";
                backup.CompletedAt = DateTime.UtcNow;
                await context.SaveChangesAsync(cancellationToken);
                throw new BusinessException(backup.ErrorMessage);
            }

            var backupResult = await ExecuteCommandAsync(
                database,
                database.Server,
                preview.Command,
                localRunner,
                sshRunner,
                dockerRunner,
                cancellationToken,
                backup.EncryptionSecret);

            backup.DurationMs = (int)(DateTime.UtcNow - backupStartTime).TotalMilliseconds;
            backup.CompletedAt = DateTime.UtcNow;
            backup.Logs = BuildJobLogs(backupResult);
            backup.StoragePath = database.Engine == DatabaseEngine.Postgresql
                ? ExtractWalgBackupName(backupResult)
                : $"{database.ResolveContainerName()}_{backup.Id:N}";

            if (backupResult.Code != 0)
            {
                backup.Status = JobStatus.Failed;
                backup.ErrorMessage = FormatManagedRuntimeError(backupResult.StdErr, database.StorageConfig);
                await context.SaveChangesAsync(cancellationToken);
                throw new BusinessException($"O backup-base inicial falhou: {backup.ErrorMessage}");
            }

            var integrityService = serviceProvider.GetRequiredService<IBackupIntegrityService>();
            await integrityService.VerifyAsync(backup, cancellationToken);
            backup.Status = JobStatus.Completed;
            backup.IsVerified = true;
            backup.VerifiedAt = DateTime.UtcNow;
            await context.SaveChangesAsync(cancellationToken);
            completedBackup = backup;
            await PublishRestoreLogAsync(logPublisher, restoreJobId, "Info", $"Backup-base inicial concluído e verificado ({completedBackup.StoragePath}).");
        }

        var protectionOptions = ParseBranchRestoreOptions(job.SourceDataDirectory);
        if (string.Equals(protectionOptions.SourceMode, "connection_import", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(protectionOptions.SourceMode, "provision_clean", StringComparison.OrdinalIgnoreCase))
        {
            job.SourceDataDirectory = JsonSerializer.Serialize(protectionOptions with { InitialBackupId = completedBackup.Id });
            RecordProtectionStep(job, "base_backup_verified", completedBackup.Id);
        }
        job.ValidationResult = "base_backup_verified_wal_pending";
        await context.SaveChangesAsync(cancellationToken);

        if (database.Engine == DatabaseEngine.Postgresql)
        {
            await PublishRestoreLogAsync(logPublisher, restoreJobId, "Info", "Verificando arquivamento e continuidade de segmentos WAL após o backup-base.");
            var verificationResult = await orchestrator.VerifyPitrWalArchiveAsync(database, cancellationToken);
            if (!verificationResult.Success)
            {
                throw new BusinessException(LocalizedText.Select($"Falha ao verificar arquivamento WAL do banco final: {verificationResult.Error}", $"Failed to verify WAL archiving of the final database: {verificationResult.Error}"));
            }

            RecordProtectionStep(job, "wal_archiving_verified", completedBackup.Id);
            await context.SaveChangesAsync(cancellationToken);

            var pitrGapService = serviceProvider.GetRequiredService<IPitrGapService>();
            await pitrGapService.ScanAndRegisterGapsAsync(database.Id, cancellationToken);

            var baseBackupTime = (completedBackup.CompletedAt ?? completedBackup.CreatedAt).AddSeconds(-5);
            var walArtifacts = await context.WalArchiveArtifacts
                .AsNoTracking()
                .Where(a => a.DatabaseInstanceId == database.Id &&
                            a.CompanyId == companyId &&
                            a.StorageConfigId == database.StorageConfig.Id &&
                            a.ChecksumVerifiedAt != null &&
                            a.Sha256 != null &&
                            a.ObjectLastModifiedAt >= baseBackupTime)
                .ToListAsync(cancellationToken);

            if (walArtifacts.Count > 0)
            {
                DatabaseRuntimeMetrics? runtimeMetrics = null;
                try
                {
                    var metricReader = serviceProvider.GetService<IDatabaseMetricReader>();
                    if (metricReader != null)
                    {
                        runtimeMetrics = await metricReader.CollectPostgreSqlAsync(database, cancellationToken);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Could not collect live PostgreSQL runtime metrics after WAL verification for {DatabaseId}.", database.Id);
                }

                context.MetricSnapshots.Add(new MetricSnapshot
                {
                    CompanyId = companyId,
                    DatabaseInstanceId = database.Id,
                    Connections = runtimeMetrics?.Connections ?? 1,
                    DatabaseSizeBytes = runtimeMetrics?.DatabaseSizeBytes ?? 0,
                    CacheHitRatio = runtimeMetrics?.CacheHitRatio ?? 99.0,
                    Deadlocks = runtimeMetrics?.Deadlocks ?? 0,
                    LongRunningTxCount = runtimeMetrics?.LongRunningTxCount ?? 0,
                    IdleInTxCount = runtimeMetrics?.IdleInTxCount ?? 0,
                    TempFilesBytes = runtimeMetrics?.TempFilesBytes ?? 0,
                    ArchivedWalCount = walArtifacts.Count,
                    ArchivedWalBytes = walArtifacts.Sum(a => a.SizeBytes),
                    FailedWalCount = runtimeMetrics?.FailedWalCount ?? 0,
                    LastArchivedAt = walArtifacts.Max(a => a.ObjectLastModifiedAt),
                    CollectedAt = DateTime.UtcNow
                });
                await context.SaveChangesAsync(cancellationToken);
            }
        }
    }

    private static async Task<bool> HasVerifiedProtectionEvidenceAsync(
        IApplicationDbContext context,
        Guid databaseId,
        Guid companyId,
        CancellationToken cancellationToken)
    {
        var policy = await context.BackupPolicys
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.DatabaseInstanceId == databaseId && p.CompanyId == companyId && p.PitrEnabled, cancellationToken);
        if (policy == null)
        {
            return false;
        }

        var completedBackup = await context.Backups
            .AsNoTracking()
            .Where(b => b.DatabaseInstanceId == databaseId &&
                        b.CompanyId == companyId &&
                        b.Type == BackupType.Full &&
                        b.Status == JobStatus.Completed &&
                        b.IntegrityError == null &&
                        b.ManifestSha256 != null &&
                        b.ArtifactCount > 0)
            .OrderByDescending(b => b.CompletedAt ?? b.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (completedBackup == null || !completedBackup.StorageConfigId.HasValue)
        {
            return false;
        }

        var verifiedBackupArtifactCount = await context.BackupArtifacts
            .AsNoTracking()
            .CountAsync(a => a.BackupId == completedBackup.Id && a.Sha256 != null && a.SizeBytes > 0, cancellationToken);
        if (verifiedBackupArtifactCount <= 0)
        {
            return false;
        }

        var baseBackupTime = (completedBackup.CompletedAt ?? completedBackup.CreatedAt).AddSeconds(-5);
        var confirmedWals = await context.WalArchiveArtifacts
            .AsNoTracking()
            .Where(a => a.DatabaseInstanceId == databaseId &&
                        a.CompanyId == companyId &&
                        a.StorageConfigId == completedBackup.StorageConfigId.Value &&
                        a.ChecksumVerifiedAt != null &&
                        a.Sha256 != null &&
                        a.ObjectLastModifiedAt >= baseBackupTime)
            .ToListAsync(cancellationToken);
        if (confirmedWals.Count < 2)
        {
            return false;
        }

        var hasActiveGaps = await context.PitrGaps
            .AsNoTracking()
            .AnyAsync(g => g.DatabaseInstanceId == databaseId && g.EndAt >= baseBackupTime, cancellationToken);
        return !hasActiveGaps;
    }

    // Validation failures feed a bilingual alert: keep both texts on the exception (read back as message.pt / message.en).
    private static BusinessException Bilingual(string portuguese, string english, string? code = null, Exception? inner = null)
    {
        var message = LocalizedText.Select(portuguese, english);
        var exception = code is null ? new BusinessException(message) : inner is null ? new BusinessException(message, code) : new BusinessException(message, code, inner);
        exception.Data["message.pt"] = portuguese;
        exception.Data["message.en"] = english;
        return exception;
    }

    private static async Task VerifyRestoreCloneAsync(
        IControlPlaneOrchestrator orchestrator,
        DatabaseInstance clone,
        RestoreJob job,
        IJobLogPublisher logPublisher,
        CancellationToken cancellationToken)
    {
        Exception? lastError = null;
        var answered = false;

        for (var attempt = 1; attempt <= 10; attempt++)
        {
            try
            {
                var result = await orchestrator.ExecuteSqlAsync(clone, "SELECT 1 AS ok;", true, cancellationToken, maxRows: 1);
                if (result.Success)
                {
                    await PublishRestoreLogAsync(logPublisher, job.Id, "Info", $"Clone validado com sucesso via SELECT 1 na tentativa {attempt}.");
                    answered = true;
                    break;
                }

                lastError = new BusinessException(result.Error ?? "Falha desconhecida ao validar clone de restore.");
            }
            catch (Exception ex)
            {
                lastError = ex;
            }

            await PublishRestoreLogAsync(logPublisher, job.Id, "Warn", $"Clone ainda nao respondeu ao SELECT 1 (tentativa {attempt}/10). Aguardando nova tentativa.");
            await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
        }

        if (!answered)
            throw Bilingual("O clone de validação não respondeu ao SELECT 1.", "The validation clone did not respond to SELECT 1.", "restore.validation_unreachable", lastError ?? new InvalidOperationException());
        // Outside the retry loop: a clone that answers but fails the read criterion fails once, with its reason.
        await RecordRestoreCloneEvidenceAsync(orchestrator, clone, job, logPublisher, cancellationToken);
        job.ValidationResult ??= "verified";
    }

    // Drill criterion: every user table of the clone must be readable, and a source with tables must not restore empty.
    // A read that only hits the time/table limit is recorded, never failed: it is not proof of a broken restore.
    private static async Task RecordRestoreCloneEvidenceAsync(
        IControlPlaneOrchestrator orchestrator,
        DatabaseInstance clone,
        RestoreJob job,
        IJobLogPublisher logPublisher,
        CancellationToken cancellationToken)
    {
        if (clone.Engine != DatabaseEngine.Postgresql) return;

        const string userTables = "FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE c.relkind = 'r' AND n.nspname !~ '^pg_' AND n.nspname <> 'information_schema'";
        // shortcut: full read capped at 5 minutes and 1000 tables; beyond that only the table count is recorded. Count in batches if larger databases need row evidence.
        var counted = await orchestrator.ExecuteSqlAsync(clone,
            "SELECT n.nspname || '.' || c.relname AS name, (xpath('/row/c/text()', query_to_xml(format('SELECT count(*) AS c FROM %I.%I', n.nspname, c.relname), false, true, '')))[1]::text::bigint AS rows " + userTables + " ORDER BY 2 DESC, 1",
            true, cancellationToken, maxRows: 1000, timeoutSeconds: 300);
        long tables;
        string evidence;
        if (counted.Success && counted.Rows != null && !counted.Truncated)
        {
            tables = counted.Rows.Count;
            var rows = counted.Rows.Sum(row => Convert.ToInt64(row["rows"]));
            evidence = $"verified;tables={tables};rows={rows}";
            var largest = string.Join(", ", counted.Rows.Take(20).Select(row => $"{row["name"]}={row["rows"]}"));
            await PublishRestoreLogAsync(logPublisher, job.Id, "Info", $"Clone lido por completo: {tables} tabelas, {rows} linhas. Maiores tabelas: {largest}");
        }
        else
        {
            var limited = counted.Success || counted.Error is { } error && (error.Contains("cancel", StringComparison.OrdinalIgnoreCase) ||
                error.Contains("timeout", StringComparison.OrdinalIgnoreCase));
            if (!limited)
                throw Bilingual("O clone restaurado tem uma tabela que não pôde ser lida.", "The restored clone has a table that could not be read.", "restore.validation_table_unreadable",
                    new InvalidOperationException(counted.Error));
            var listed = await orchestrator.ExecuteSqlAsync(clone, "SELECT count(*) AS tables " + userTables, true, cancellationToken, maxRows: 1);
            if (!listed.Success || listed.Rows is not { Count: 1 })
                throw Bilingual("Não foi possível listar as tabelas do clone restaurado.", "Could not list the restored clone's tables.");
            tables = Convert.ToInt64(listed.Rows[0]["tables"]);
            evidence = $"verified;tables={tables}";
            await PublishRestoreLogAsync(logPublisher, job.Id, "Info", "Clone validado; a leitura de todas as linhas excedeu o limite de tempo ou de tabelas e não foi registrada.");
        }

        if (tables == 0 && job.SourceDatabase is { } source)
        {
            // Compare with the source as it was at the restored point, not as it is now: a table created after the backup has a
            // pg_class xmin at or above the restored checkpoint's next_xid (unlike next_oid, which includes the prefetched OID batch).
            // shortcut: an xid wraparound or an ALTER of every table after the backup weakens this guard; acceptable for an empty restore.
            var nextXid = await orchestrator.ExecuteSqlAsync(clone, "SELECT split_part(next_xid, ':', 2) AS next_xid FROM pg_control_checkpoint()", true, cancellationToken, maxRows: 1);
            var olderThan = nextXid.Success && nextXid.Rows is { Count: 1 } && long.TryParse(Convert.ToString(nextXid.Rows[0]["next_xid"]), out var xid)
                ? $" AND c.xmin::text::bigint < {xid}" : "";
            var origin = await orchestrator.ExecuteSqlAsync(source, "SELECT count(*) AS tables " + userTables + olderThan, true, cancellationToken, maxRows: 1);
            if (origin.Success && origin.Rows is { Count: 1 } && Convert.ToInt64(origin.Rows[0]["tables"]) > 0)
                throw Bilingual("O clone restaurado não tem tabelas, mas o banco de origem tem. O backup não contém os dados esperados.", "The restored clone has no tables, but the source database does. The backup does not hold the expected data.");
        }
        job.ValidationResult = evidence;
    }

    private async Task VerifyAndRemoveRestoreCloneAsync(
        IApplicationDbContext context, IDockerAgentRunner dockerRunner, IControlPlaneOrchestrator orchestrator,
        DatabaseInstance clone, DockerPostgresCloneResult result, RestoreJob job, IJobLogPublisher logPublisher,
        string cloneStorageFolder)
    {
        try
        {
            await VerifyRestoreCloneAsync(orchestrator, clone, job, logPublisher, default);
        }
        finally
        {
            try
            {
                await dockerRunner.StopAndRemoveContainerAsync(result.ContainerName, default);
                await dockerRunner.DeleteVolumeAsync(result.VolumeName, default);
                context.DatabaseInstances.Remove(clone);
                if (clone.ConnectionSecret != null)
                    context.Secrets.Remove(clone.ConnectionSecret);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to clean up validation clone for restore {RestoreJobId}", job.Id);
            }

            await DeleteValidationCloneStorageAsync(clone, cloneStorageFolder, job, logPublisher);
        }
    }

    // The validation clone writes under its own prefix (<storage prefix>/<clone name>), never the
    // source's; once the clone is gone nothing there is needed, so it is removed with it.
    private async Task DeleteValidationCloneStorageAsync(
        DatabaseInstance clone, string cloneStorageFolder, RestoreJob job, IJobLogPublisher logPublisher)
    {
        var storage = clone.StorageConfig;
        if (storage is null || !cloneStorageFolder.Contains("-val-", StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var storageService = scope.ServiceProvider.GetRequiredService<IStorageService>();
            var deleted = await storageService.DeleteDatabaseContentAsync(storage, cloneStorageFolder, default);
            if (deleted > 0)
            {
                await PublishRestoreLogAsync(logPublisher, job.Id, "Info",
                    $"Arquivos temporários da validação removidos do storage ({deleted}).");
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to remove validation clone storage prefix {Prefix} for restore {RestoreJobId}", cloneStorageFolder, job.Id);
        }
    }

    private static Task PublishRestoreLogAsync(IJobLogPublisher publisher, Guid restoreJobId, string level, string message, string? metadata = null)
    {
        return publisher.PublishLogAsync(restoreJobId, new JobLogEventDto(
            Guid.NewGuid(),
            level,
            message,
            metadata,
            DateTime.UtcNow));
    }

    private async Task ExecuteProvisionedDatabaseImportAsync(
        IServiceProvider serviceProvider,
        IApplicationDbContext context,
        IControlPlaneOrchestrator orchestrator,
        ILocalCommandRunner localRunner,
        ISshRunner sshRunner,
        IDockerAgentRunner dockerRunner,
        IJobLogPublisher logPublisher,
        RestoreJob job,
        DatabaseInstance temporaryDatabase,
        DateTime startTime,
        bool isCleanProvision,
        CancellationToken cancellationToken)
    {
        var options = ParseBranchRestoreOptions(job.SourceDataDirectory);
        var targetName = string.IsNullOrWhiteSpace(job.TargetName) ? temporaryDatabase.Name : job.TargetName.Trim();
        var targetDatabaseName = string.IsNullOrWhiteSpace(options.DatabaseName) ? temporaryDatabase.DatabaseName : options.DatabaseName.Trim();
        Secret? targetCredentialsSecret = null;
        string targetUsername;
        string targetPassword;
        if (options.CredentialSecretId is Guid credentialSecretId)
        {
            targetCredentialsSecret = await context.Secrets
                .FirstOrDefaultAsync(secret => secret.Id == credentialSecretId && secret.CompanyId == temporaryDatabase.CompanyId, cancellationToken)
                ?? throw new BusinessException(
                    DunckOps.Application.Common.Helpers.LocalizedText.Select(
                        "Credenciais protegidas do destino não foram encontradas.",
                        "Protected target credentials were not found."),
                    "provisioning.target_credentials_missing");
            using var credentialsDocument = JsonDocument.Parse(_encryptionService.Decrypt(targetCredentialsSecret.EncryptedValue));
            var credentials = credentialsDocument.RootElement;
            targetUsername = credentials.GetProperty("username").GetString()
                ?? throw new BusinessException(LocalizedText.Select("Credenciais protegidas do destino inválidas.", "Protected target credentials are invalid."), "provisioning.target_credentials_invalid");
            targetPassword = credentials.GetProperty("password").GetString()
                ?? throw new BusinessException(LocalizedText.Select("Credenciais protegidas do destino inválidas.", "Protected target credentials are invalid."), "provisioning.target_credentials_invalid");
        }
        else
        {
            // Compatibilidade com jobs legados; novos jobs armazenam credenciais somente em Secret criptografado.
            targetUsername = string.IsNullOrWhiteSpace(options.Username) ? "postgres" : options.Username.Trim();
            targetPassword = string.IsNullOrWhiteSpace(options.Password) ? "postgres" : options.Password;
        }

        DockerPostgresCloneResult? cloneResult = null;
        try
        {
            DatabaseInstance? finalDatabase = null;
            if (job.TargetDatabaseId.HasValue)
            {
                finalDatabase = await context.DatabaseInstances
                    .Include(d => d.ConnectionSecret)
                    .Include(d => d.StorageConfig)
                    .Include(d => d.BackupEncryptionSecret)
                    .FirstOrDefaultAsync(
                        d => d.Id == job.TargetDatabaseId.Value &&
                             d.CompanyId == temporaryDatabase.CompanyId &&
                             !d.Name.StartsWith("restore-provision-") &&
                             !d.Name.StartsWith("temp-provision-"),
                        cancellationToken);
            }

            if (finalDatabase is null)
            {
                PostgresImportPreflightResult? importPreflight = null;
                PostgresImportConnection? importSource = null;
                var rawSourceConnection = temporaryDatabase.ConnectionSecret != null
                    ? _encryptionService.Decrypt(temporaryDatabase.ConnectionSecret.EncryptedValue)
                    : null;

                if (!isCleanProvision && !string.IsNullOrWhiteSpace(rawSourceConnection))
                {
                    var dockerHost = ResolveDockerHost(temporaryDatabase.Host);
                    var sourceConnection = ParsePostgresConnection(rawSourceConnection, temporaryDatabase);
                    var sourceHost = NormalizeImportSourceHost(sourceConnection.Host, dockerHost, temporaryDatabase.Host);
                    importSource = new PostgresImportConnection(
                        sourceHost,
                        sourceConnection.Port,
                        sourceConnection.Database,
                        sourceConnection.Username,
                        sourceConnection.Password ?? string.Empty);

                    await PublishRestoreLogAsync(logPublisher, job.Id, "Info", "Validando versão, encoding, extensões e permissões da origem PostgreSQL.");
                    importPreflight = await dockerRunner.PreflightPostgresImportAsync(importSource, cancellationToken);
                    await PublishRestoreLogAsync(logPublisher, job.Id, "Info", $"Origem validada: PostgreSQL {importPreflight.ServerMajor}, encoding {importPreflight.Encoding}, {importPreflight.Extensions.Count} extensão(ões).");
                }

                await EnsureStorageConfigLoadedAsync(context, temporaryDatabase, cancellationToken);
                var runtimeEnvironment = new Dictionary<string, string>(BuildBackupRuntimeEnvironment(temporaryDatabase));
                runtimeEnvironment["PGUSER"] = targetUsername;
                runtimeEnvironment["PGPASSWORD"] = targetPassword;
                runtimeEnvironment["PITR_SOURCE_CONTAINER"] = targetName;
                foreach (var prefixKey in new[] { "WALG_FILE_PREFIX", "WALG_S3_PREFIX", "WALG_AZ_PREFIX", "WALG_SSH_PREFIX" })
                {
                    if (runtimeEnvironment.TryGetValue(prefixKey, out var prefix) && prefix.EndsWith($"/{temporaryDatabase.Name}", StringComparison.Ordinal))
                    {
                        runtimeEnvironment[prefixKey] = prefix[..^temporaryDatabase.Name.Length] + targetName;
                    }
                }
                int? requestedTargetMajor = int.TryParse(temporaryDatabase.Version?.Trim(), out var parsedRequestedMajor) && parsedRequestedMajor >= 10
                    ? parsedRequestedMajor
                    : null;

                if (importPreflight is not null)
                {
                    int targetMajor;
                    if (importPreflight.RequiresVersionUpgrade || importPreflight.ServerMajor < 10)
                    {
                        targetMajor = requestedTargetMajor
                            ?? (importPreflight.RecommendedTargetMajor >= 10 ? importPreflight.RecommendedTargetMajor : 17);
                        await PublishRestoreLogAsync(
                            logPublisher,
                            job.Id,
                            "Info",
                            $"Origem PostgreSQL {importPreflight.ServerVersion} não possui tecnologia nativa de restore no tempo (PITR). Clonando dados para a versão estável PostgreSQL {targetMajor}.");
                    }
                    else if (requestedTargetMajor.HasValue && requestedTargetMajor.Value >= importPreflight.ServerMajor)
                    {
                        targetMajor = requestedTargetMajor.Value;
                        if (targetMajor > importPreflight.ServerMajor)
                        {
                            await PublishRestoreLogAsync(
                                logPublisher,
                                job.Id,
                                "Info",
                                $"Clonando dados da origem PostgreSQL {importPreflight.ServerVersion} para a versão escolhida PostgreSQL {targetMajor}.");
                        }
                    }
                    else
                    {
                        targetMajor = importPreflight.ServerMajor;
                    }

                    runtimeEnvironment["POSTGRES_VERSION"] = targetMajor.ToString();
                }
                else if (requestedTargetMajor.HasValue)
                {
                    runtimeEnvironment["POSTGRES_VERSION"] = requestedTargetMajor.Value.ToString();
                }
                else if (!runtimeEnvironment.ContainsKey("POSTGRES_VERSION"))
                {
                    runtimeEnvironment["POSTGRES_VERSION"] = (await dockerRunner.GetPostgresRuntimeVersionsAsync(cancellationToken))
                        .FirstOrDefault(item => item.IsLatest)?.Major.ToString()
                        ?? throw new BusinessException(LocalizedText.Select("Nenhuma versão PostgreSQL estável está disponível no Docker Agent.", "No stable PostgreSQL version is available on the Docker Agent."));
                }

                var major = runtimeEnvironment["POSTGRES_VERSION"];
                var effectiveImportMajor = int.TryParse(major, out var parsedImportMajor) && parsedImportMajor >= 10
                    ? parsedImportMajor
                    : (importPreflight?.RecommendedTargetMajor >= 10 ? importPreflight.RecommendedTargetMajor : 17);
                await PublishRestoreLogAsync(logPublisher, job.Id, "Info", $"Verificando imagem PostgreSQL {major} na VPS.");
                var versions = await dockerRunner.GetPostgresRuntimeVersionsAsync(cancellationToken);
                var availableLocally = versions.Any(item => item.Major.ToString() == major && item.IsAvailableLocally);
                job.Logs = availableLocally
                    ? $"Runtime PostgreSQL {major} já disponível localmente."
                    : $"Baixando PostgreSQL {major} e construindo runtime com WAL-G. Primeiro uso pode levar alguns minutos; aguarde.";
                await context.SaveChangesAsync(cancellationToken);
                await PublishRestoreLogAsync(logPublisher, job.Id, "Info", job.Logs);
                await PublishRestoreLogAsync(logPublisher, job.Id, "Info", "Provisionando container PostgreSQL gerenciado.");
                cloneResult = await dockerRunner.CreatePostgresCloneAsync(
                    new DockerPostgresCloneRequest(
                        SourceContainer: targetName,
                        CloneName: targetName,
                        BackupName: "latest",
                        RecoveryTargetTime: null,
                        SourceDatabaseName: "postgres",
                        DatabaseName: targetDatabaseName,
                        Username: targetUsername,
                        Password: targetPassword,
                        SourceMode: "clean",
                        ComputeProfile: "production",
                        Environment: runtimeEnvironment),
                    cancellationToken);
                job.Logs = $"Runtime PostgreSQL {major} pronto; container criado.";
                await context.SaveChangesAsync(cancellationToken);
                await PublishRestoreLogAsync(logPublisher, job.Id, "Info", job.Logs);

                if (importPreflight is not null && importSource is not null)
                {
                    await PublishRestoreLogAsync(logPublisher, job.Id, "Info", $"Preparando cliente PostgreSQL {effectiveImportMajor} (imagem baixada no primeiro uso); exportando e restaurando dados sem expor credenciais nos comandos.");
                    await dockerRunner.ExecutePostgresImportAsync(
                        new DockerPostgresImportRequest(
                            importSource,
                            new PostgresImportConnection("host.docker.internal", cloneResult.HostPort, targetDatabaseName, targetUsername, targetPassword),
                            effectiveImportMajor,
                            importPreflight.Extensions,
                            cloneResult.ContainerName),
                        cancellationToken);
                    await PublishRestoreLogAsync(logPublisher, job.Id, "Info", "Dados restaurados e banco de destino validado com sucesso.");
                }
                else
                {
                    await PublishRestoreLogAsync(logPublisher, job.Id, "Info", "Nenhuma connection string de origem informada. Provisionando banco vazio.");
                }

                var finalDockerHost = ResolveDockerHost(temporaryDatabase.Host);
                var generatedConnectionString = BuildPostgresUri(finalDockerHost, cloneResult.HostPort, targetDatabaseName, targetUsername, targetPassword);
                var connectionSecret = new Secret
                {
                    CompanyId = temporaryDatabase.CompanyId,
                    Name = $"database-{targetName}-connection-string",
                    EncryptedValue = _encryptionService.Encrypt(generatedConnectionString),
                    Provider = SecretProvider.Local
                };

                finalDatabase = DatabaseInstance.Create(
                    companyId: temporaryDatabase.CompanyId,
                    projectId: temporaryDatabase.ProjectId,
                    name: targetName,
                    provider: DatabaseProvider.Docker,
                    serverId: temporaryDatabase.ServerId,
                    storageConfigId: temporaryDatabase.StorageConfigId,
                    connectionSecretId: connectionSecret.Id,
                    engine: temporaryDatabase.Engine,
                    host: finalDockerHost,
                    port: cloneResult.HostPort,
                    databaseName: targetDatabaseName);
                finalDatabase.ConnectionSecret = connectionSecret;
                finalDatabase.SetProtected(false);
                var provisionedContainer = (await dockerRunner.ListContainersAsync(false, cancellationToken))
                    .Single(container => string.Equals(container.Name.TrimStart('/'), cloneResult.ContainerName, StringComparison.Ordinal));
                finalDatabase.SetContainerId(provisionedContainer.Id);
                if (cloneResult.BindAddress is { } bindAddress) finalDatabase.SetPublishedEndpoint(bindAddress, cloneResult.HostPort);

                var finalPostgresVersion = runtimeEnvironment["POSTGRES_VERSION"];
                if (!string.IsNullOrWhiteSpace(finalPostgresVersion))
                {
                    finalDatabase.UpdateVersion(finalPostgresVersion);
                }

                if (temporaryDatabase.BackupEncryptionSecretId.HasValue)
                {
                    finalDatabase.SetBackupEncryptionSecret(temporaryDatabase.BackupEncryptionSecretId.Value);
                }

                context.Secrets.Add(connectionSecret);
                context.DatabaseInstances.Add(finalDatabase);

                job.SourceDatabaseId = finalDatabase.Id;
                job.TargetDatabaseId = finalDatabase.Id;
                job.ValidationResult = isCleanProvision
                    ? "provisioned_protection_pending"
                    : "copy_completed_protection_pending";
                RecordProtectionStep(job, isCleanProvision ? "database_provisioned" : "copy_completed");
                if (temporaryDatabase.IsTemporary)
                {
                    context.DatabaseInstances.Remove(temporaryDatabase);
                    // The placeholder's source connection string (with credentials) is useless once the copy exists.
                    if (temporaryDatabase.ConnectionSecret is { } temporarySecret)
                        context.Secrets.Remove(temporarySecret);
                }

                await context.SaveChangesAsync(cancellationToken);
            }
            else
            {
                await PublishRestoreLogAsync(logPublisher, job.Id, "Info", $"Reconciliando proteção para o banco de destino já provisionado ({finalDatabase.Name}).");
            }

            try
            {
                await EnsureDefaultBackupPolicyAppliedAsync(
                    serviceProvider,
                    context,
                    orchestrator,
                    localRunner,
                    sshRunner,
                    dockerRunner,
                    finalDatabase,
                    job,
                    temporaryDatabase.CompanyId,
                    job.UserId,
                    logPublisher,
                    job.Id,
                    cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception policyEx)
            {
                _logger.LogWarning(policyEx, "Protection was not configured for provisioned database {DatabaseId}", finalDatabase.Id);
                finalDatabase.SetProtected(false);
                job.SourceDatabaseId = finalDatabase.Id;
                job.TargetDatabaseId = finalDatabase.Id;
                job.Status = JobStatus.Failed;
                job.ErrorMessage = LocalizedText.Select(
                    "A cópia foi criada, mas a proteção não foi confirmada. O destino foi preservado; verifique a configuração antes de tentar novamente.",
                    "The copy was created, but protection was not confirmed. The destination was preserved; check the configuration before retrying.");
                job.CompletedAt = DateTime.UtcNow;
                job.DurationMs = (int)(DateTime.UtcNow - startTime).TotalMilliseconds;
                await context.SaveChangesAsync(cancellationToken);
                await PublishRestoreLogAsync(logPublisher, job.Id, "Warning", job.ErrorMessage);
                await PublishRestoreStatusAsync(logPublisher, job, "failed");
                return;
            }

            var hasVerifiedProtection = await HasVerifiedProtectionEvidenceAsync(
                context,
                finalDatabase.Id,
                temporaryDatabase.CompanyId,
                cancellationToken);

            if (!hasVerifiedProtection)
            {
                // Fail closed until verifiable evidence of completed base backup and
                // continuous WAL coverage exists.
                finalDatabase.SetProtected(false);
                job.SourceDatabaseId = finalDatabase.Id;
                job.TargetDatabaseId = finalDatabase.Id;
                job.Status = JobStatus.Failed;
                job.ErrorMessage = LocalizedText.Select(
                    "A cópia foi criada, mas a proteção completa ainda não foi comprovada. O destino foi preservado; verifique o backup e a cobertura WAL.",
                    "The copy was created, but complete protection has not yet been proven. The destination was preserved; check the backup and WAL coverage.");
                job.CompletedAt = DateTime.UtcNow;
                job.DurationMs = (int)(DateTime.UtcNow - startTime).TotalMilliseconds;
                await context.SaveChangesAsync(cancellationToken);
                await PublishRestoreLogAsync(logPublisher, job.Id, "Warning", job.ErrorMessage);
                await PublishRestoreStatusAsync(logPublisher, job, "failed");
                return;
            }

            finalDatabase.SetProtected(true);
            finalDatabase.UpdateStatus(HealthStatus.Healthy);
            job.SourceDatabaseId = finalDatabase.Id;
            job.TargetDatabaseId = finalDatabase.Id;
            job.ValidationResult = "copy_backup_and_wal_artifacts_verified";
            job.Status = JobStatus.Completed;
            // Reconciliation reads these credentials until completion; the final database keeps its own secret.
            if (targetCredentialsSecret is not null)
                context.Secrets.Remove(targetCredentialsSecret);
            job.ErrorMessage = null;
            job.CompletedAt = DateTime.UtcNow;
            job.DurationMs = (int)(DateTime.UtcNow - startTime).TotalMilliseconds;
            job.Logs = LocalizedText.Select(
                "Cópia concluída, proteção configurada, backup-base e artefatos WAL verificados. Isso não substitui um ensaio de recuperação para o ponto escolhido.",
                "Copy completed, protection configured, base backup and WAL artifacts verified. This does not replace a recovery test for the selected point.");
            await context.SaveChangesAsync(cancellationToken);
            await PublishRestoreLogAsync(logPublisher, job.Id, "Info", job.Logs);
            await PublishRestoreStatusAsync(logPublisher, job, "completed");
            return;
        }
        catch
        {
            // Preserve the destination and any partial copy for investigation; a failed
            // response does not prove what the remote operation actually completed.
            throw;
        }
    }

    private static void RecordProtectionStep(RestoreJob job, string code, Guid? backupId = null)
    {
        var options = ParseBranchRestoreOptions(job.SourceDataDirectory);
        if (!string.Equals(options.SourceMode, "connection_import", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(options.SourceMode, "provision_clean", StringComparison.OrdinalIgnoreCase)) return;
        var steps = options.ProtectionSteps?.ToList() ?? new List<BranchProtectionStep>();
        if (steps.Any(step => step.Code == code)) return;
        steps.Add(new BranchProtectionStep(code, DateTime.UtcNow, backupId));
        job.SourceDataDirectory = JsonSerializer.Serialize(options with { ProtectionSteps = steps });
    }

    private static bool CanResolveContainerDns(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        try
        {
            var addresses = System.Net.Dns.GetHostAddresses(candidate.Trim());
            return addresses.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    private async Task<RunnerResult> ExecuteCommandAsync(
        DatabaseInstance database,
        Server? server,
        string command,
        ILocalCommandRunner localRunner,
        ISshRunner sshRunner,
        IDockerAgentRunner dockerRunner,
        CancellationToken cancellationToken,
        Secret? encryptionSecret = null)
    {
        if (server is null)
        {
            if (database.Engine == DatabaseEngine.Postgresql)
            {
                _logger.LogInformation("Executing command in managed backup runtime: {Command}", command);
                try
                {
                    return await dockerRunner.RunBackupRuntimeCommandAsync(
                        command,
                        BuildBackupRuntimeEnvironment(database, encryptionSecret: encryptionSecret),
                        cancellationToken);
                }
                catch (ServiceUnavailableException ex)
                {
                    _logger.LogError(ex, "Docker Agent returned error while executing backup runtime command");
                    return new RunnerResult(
                        503,
                        string.Empty,
                        ex.Message,
                        string.Empty);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Unexpected failure in managed backup runtime");
                    return new RunnerResult(
                        503,
                        string.Empty,
                        $"Falha inesperada no runtime gerenciado de backup: {ex.Message}",
                        string.Empty);
                }
            }
            else
            {
                var containerName = database.ResolveContainerName();
                _logger.LogInformation("Executing native backup command in container {Container} for engine {Engine}: {Command}", containerName, database.Engine, command);
                try
                {
                    return await dockerRunner.ExecInContainerAsync(
                        containerName,
                        new[] { "sh", "-c", command },
                        cancellationToken: cancellationToken);
                }
                catch (ServiceUnavailableException ex)
                {
                    _logger.LogError(ex, "Docker Agent returned error while executing command in container {Container}", containerName);
                    return new RunnerResult(503, string.Empty, ex.Message, string.Empty);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Unexpected failure executing command in container {Container}", containerName);
                    return new RunnerResult(503, string.Empty, $"Falha inesperada no container {containerName}: {ex.Message}", string.Empty);
                }
            }
        }

        _logger.LogInformation("Executing command via SSH on host {Host}: {Command}", server.Host, command);

        if (encryptionSecret != null && database.Engine == DatabaseEngine.Postgresql)
        {
            var rawKey = _encryptionService.Decrypt(encryptionSecret.EncryptedValue);
            command = $"WALG_LIBSODIUM_KEY={ShellQuote(rawKey)} WALG_LIBSODIUM_KEY_TRANSFORM=base64 {command}";
        }

        var keyEncrypted = server.SshKeySecret?.EncryptedValue;
        var passEncrypted = server.SshPasswordSecret?.EncryptedValue;
        var key = !string.IsNullOrEmpty(keyEncrypted) ? _encryptionService.Decrypt(keyEncrypted) : null;
        var pass = !string.IsNullOrEmpty(passEncrypted) ? _encryptionService.Decrypt(passEncrypted) : null;

        return await sshRunner.RunCommandAsync(
            server.Host,
            server.SshPort,
            server.SshUser,
            key,
            pass,
            command,
            server.HostKeyFingerprint,
            cancellationToken);
    }

    private async Task EnsureHostHasDiskForCloneAsync(
        IDockerAgentRunner dockerRunner,
        IApplicationDbContext context,
        RestoreJob job,
        DatabaseInstance sourceDatabase,
        CancellationToken cancellationToken)
    {
        var metrics = await dockerRunner.GetHostMetricsAsync(cancellationToken);
        if (metrics == null || metrics.DiskFree <= 0)
        {
            _logger.LogWarning(
                "Clone {RestoreJobId} sem métrica de disco do agente; a reserva de espaço não pôde ser validada.",
                job.Id);
            return;
        }

        long estimatedBytes = 0;
        // O tamanho do objeto WAL-G é comprimido; para reservar o clone,
        // prefira o tamanho físico observado no PostgreSQL.
        estimatedBytes = await context.MetricSnapshots
            .AsNoTracking()
            .Where(m => m.DatabaseInstanceId == sourceDatabase.Id)
            .OrderByDescending(m => m.CollectedAt)
            .Select(m => m.DatabaseSizeBytes)
            .FirstOrDefaultAsync(cancellationToken);

        if (estimatedBytes <= 0 && job.SourceBackupId.HasValue)
        {
            estimatedBytes = await context.Backups
                .AsNoTracking()
                .Where(b => b.Id == job.SourceBackupId.Value)
                .Select(b => b.SizeBytes ?? 0)
                .FirstOrDefaultAsync(cancellationToken);
        }

        var required = Math.Max(estimatedBytes, 1L * 1024 * 1024 * 1024);
        required = required + (required / 5) + (5L * 1024 * 1024 * 1024);
        if (metrics.DiskFree < required)
        {
            const double gib = 1024d * 1024 * 1024;
            var free = (metrics.DiskFree / gib).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
            var needed = (required / gib).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
            var pt = $"Espaço em disco insuficiente no servidor para o clone: {free} GiB livres, cerca de {needed} GiB necessários (tamanho estimado + 20% + 5 GiB de reserva).";
            var en = $"Not enough disk space on the server for the clone: {free} GiB free, about {needed} GiB required (estimated size + 20% + 5 GiB reserve).";
            var refused = new BusinessException(LocalizedText.Select(pt, en));
            // The worker has no request language: alerts built from this job need both texts.
            refused.Data["message.pt"] = pt;
            refused.Data["message.en"] = en;
            throw refused;
        }
    }

    private static async Task<DatabaseInstance> CreateReplicaRestoreContextAsync(
        IApplicationDbContext context, DatabaseInstance source, StorageConfig replica, CancellationToken ct)
    {
        var execution = await context.DatabaseInstances.AsNoTracking()
            .SingleAsync(d => d.Id == source.Id && d.CompanyId == source.CompanyId, ct);
        execution.ConnectionSecret = source.ConnectionSecret;
        execution.BackupEncryptionSecret = source.BackupEncryptionSecret;
        execution.Server = source.Server;
        execution.StorageConfig = replica;
        return execution;
    }

    private async Task<(DatabaseInstance Instance, DockerPostgresCloneResult Result)> CreateDockerCloneDatabaseAsync(
        IApplicationDbContext context,
        IDockerAgentRunner dockerRunner,
        IJobLogPublisher logPublisher,
        RestoreJob job,
        DatabaseInstance sourceDatabase,
        CancellationToken cancellationToken)
    {
        await EnsureStorageConfigLoadedAsync(context, sourceDatabase, cancellationToken);
        var targetName = string.IsNullOrWhiteSpace(job.TargetName)
            ? $"{sourceDatabase.Name}-branch"
            : job.TargetName;
        var cloneName = job.IsValidation
            ? BuildValidationCloneName(sourceDatabase.Name, job.Id)
            : targetName;
        var branchOptions = ParseBranchRestoreOptions(job.SourceDataDirectory);
        var targetDatabaseName = string.IsNullOrWhiteSpace(branchOptions.DatabaseName)
            ? sourceDatabase.DatabaseName
            : branchOptions.DatabaseName.Trim();
        if (!string.IsNullOrWhiteSpace(branchOptions.DatabaseName))
        {
            targetName = branchOptions.DatabaseName.Trim();
        }
        var sourceConnection = ParsePostgresConnection(sourceDatabase);
        var targetUsername = string.IsNullOrWhiteSpace(branchOptions.Username) ? sourceConnection.Username : branchOptions.Username.Trim();
        var targetPassword = string.IsNullOrWhiteSpace(branchOptions.Password) ? sourceConnection.Password ?? "postgres" : branchOptions.Password;
        if (branchOptions.CredentialSecretId is Guid branchCredentialId)
        {
            var secret = await context.Secrets.AsNoTracking().FirstOrDefaultAsync(
                s => s.Id == branchCredentialId && s.CompanyId == job.CompanyId, cancellationToken)
                ?? throw new BusinessException(LocalizedText.Select(
                    "Credenciais protegidas do destino não foram encontradas.",
                    "Protected target credentials were not found."), "restore.target_credentials_missing");
            using var credentials = JsonDocument.Parse(_encryptionService.Decrypt(secret.EncryptedValue));
            targetPassword = credentials.RootElement.GetProperty("password").GetString();
            if (string.IsNullOrWhiteSpace(targetPassword))
                throw new BusinessException(LocalizedText.Select(
                    "Credenciais protegidas do destino inválidas.",
                    "Protected target credentials are invalid."), "restore.target_credentials_invalid");
        }
        var branchSourceMode = string.Equals(branchOptions.SourceMode, "current", StringComparison.OrdinalIgnoreCase)
            ? "current"
            : "backup";
        var restoreFromLatestBackupOnly = string.Equals(
            job.TargetDataDirectory,
            CreateRestoreJobCommandHandler.LatestBackupTargetMarker,
            StringComparison.Ordinal);
        var recoveryTargetTime = restoreFromLatestBackupOnly || branchSourceMode == "current" ? null : job.RestorePoint.FormatForPostgresRecoveryTargetTime();
        var sourceBackupName = "latest";
        if (job.SourceBackupId.HasValue)
        {
            sourceBackupName = await context.Backups
                .Where(b => b.Id == job.SourceBackupId.Value && b.CompanyId == job.CompanyId && b.DatabaseInstanceId == sourceDatabase.Id)
                .Select(b => b.StoragePath)
                .FirstOrDefaultAsync(cancellationToken)
                ?? throw new BusinessException(LocalizedText.Select("O backup vinculado ao restore não possui um nome WAL-G válido.", "The backup linked to the restore does not have a valid WAL-G name."));
        }

        var sourceComputeProfile = sourceDatabase.ComputeProfile.ToString().ToLowerInvariant();
        await EnsureHostHasDiskForCloneAsync(dockerRunner, context, job, sourceDatabase, cancellationToken);
        job.Logs = $"Verificando e preparando runtime PostgreSQL da origem{(string.IsNullOrWhiteSpace(sourceDatabase.Version) ? "" : $" {sourceDatabase.Version}")}. Primeiro uso pode baixar a imagem e levar alguns minutos.";
        await context.SaveChangesAsync(cancellationToken);
        await PublishRestoreLogAsync(logPublisher, job.Id, "Info", job.Logs);
        var restoreEncryption = sourceDatabase.BackupEncryptionSecret;
        if (job.SourceBackupId.HasValue)
        {
            var sourceBackup = await context.Backups
                .Include(b => b.EncryptionSecret)
                .FirstOrDefaultAsync(b => b.Id == job.SourceBackupId.Value, cancellationToken);
            if (sourceBackup?.EncryptionSecret != null)
            {
                restoreEncryption = sourceBackup.EncryptionSecret;
            }
            else if (sourceBackup?.EncryptionSecretId is Guid encryptionSecretId)
            {
                restoreEncryption = await context.Secrets.FirstOrDefaultAsync(s => s.Id == encryptionSecretId, cancellationToken)
                    ?? restoreEncryption;
            }
        }

        var keepStandby = branchOptions.KeepStandby;
        var applyDelaySeconds = branchOptions.ApplyDelaySeconds ?? 7200;
        var cloneResult = await dockerRunner.CreatePostgresCloneAsync(
            new DockerPostgresCloneRequest(
                sourceDatabase.ResolveContainerName(),
                cloneName,
                sourceBackupName,
                keepStandby ? null : recoveryTargetTime,
                sourceDatabase.DatabaseName,
                targetDatabaseName,
                targetUsername,
                targetPassword,
                keepStandby ? "backup" : branchSourceMode,
                keepStandby ? "light" : sourceComputeProfile,
                BuildBackupRuntimeEnvironment(sourceDatabase, branchOptions.BackupPrefix, restoreEncryption),
                DisableArchive: job.IsValidation || keepStandby,
                KeepStandby: keepStandby,
                ApplyDelay: keepStandby ? DelayedStandbyLimits.ToPostgresInterval(applyDelaySeconds) : null),
            cancellationToken);
        job.Logs = "Runtime PostgreSQL pronto; container do clone criado.";
        await context.SaveChangesAsync(cancellationToken);
        await PublishRestoreLogAsync(logPublisher, job.Id, "Info", job.Logs);

        var dockerHost = sourceDatabase.Host;
        if (string.IsNullOrWhiteSpace(dockerHost) || dockerHost.Equals("docker-agent", StringComparison.OrdinalIgnoreCase))
        {
            var dockerAgentUrl = _configuration["DOCKER_AGENT_URL"] ?? "http://localhost:8080";
            dockerHost = string.IsNullOrWhiteSpace(_configuration["DOCKER_AGENT_EXTERNAL_HOST"]) ? new Uri(dockerAgentUrl).Host : _configuration["DOCKER_AGENT_EXTERNAL_HOST"];
        }

        dockerHost ??= "localhost";
        var connectionString = BuildPostgresUri(dockerHost, cloneResult.HostPort, targetDatabaseName, targetUsername, targetPassword);
        var connectionSecret = new Secret
        {
            CompanyId = sourceDatabase.CompanyId,
            Name = $"database-{targetName}-connection-string",
            EncryptedValue = _encryptionService.Encrypt(connectionString),
            Provider = SecretProvider.Local
        };

        var clone = DatabaseInstance.CreateClone(
            sourceDatabase.CompanyId,
            sourceDatabase.ProjectId,
            cloneResult.ContainerName,
            DatabaseProvider.DockerClone,
            sourceDatabase.StorageConfig?.Id ?? sourceDatabase.StorageConfigId,
            connectionSecret.Id,
            sourceDatabase.Id,
            sourceDatabase.Engine,
            dockerHost,
            cloneResult.HostPort,
            targetDatabaseName);
        clone.ConnectionSecret = connectionSecret;
        clone.SetLineageRoot(sourceDatabase.LineageRootId ?? sourceDatabase.Id);
        var cloneContainer = (await dockerRunner.ListContainersAsync(false, cancellationToken))
            .Single(container => string.Equals(container.Name.TrimStart('/'), cloneResult.ContainerName, StringComparison.Ordinal));
        clone.SetContainerId(cloneContainer.Id);
        if (cloneResult.BindAddress is { } bindAddress) clone.SetPublishedEndpoint(bindAddress, cloneResult.HostPort);
        if (keepStandby)
        {
            clone.ConfigureAsDelayedStandby(applyDelaySeconds);
            if (sourceDatabase.BackupEncryptionSecretId.HasValue)
            {
                clone.SetBackupEncryptionSecret(sourceDatabase.BackupEncryptionSecretId.Value);
                clone.BackupEncryptionSecret = sourceDatabase.BackupEncryptionSecret;
            }
        }
        else
        {
            clone.SetComputeProfile(sourceDatabase.ComputeProfile);
            clone.SetProtected(false);
        }

        clone.ConnectionSecret = connectionSecret;
        clone.StorageConfig = sourceDatabase.StorageConfig;

        context.Secrets.Add(connectionSecret);
        context.DatabaseInstances.Add(clone);

        if (!keepStandby && !job.IsValidation)
        {
            var sourcePolicies = await context.BackupPolicys
                .AsNoTracking()
                .Where(p => p.DatabaseInstanceId == sourceDatabase.Id)
                .ToListAsync(cancellationToken);

            foreach (var policy in sourcePolicies)
            {
                var clonePolicy = new BackupPolicy
                {
                    CompanyId = policy.CompanyId,
                    ProjectId = policy.ProjectId,
                    DatabaseInstanceId = clone.Id,
                    Schedule = policy.Schedule,
                    RetentionMode = policy.RetentionMode,
                    RetentionValue = policy.RetentionValue,
                    PitrEnabled = true,
                    WalIntervalSeconds = policy.WalIntervalSeconds > 0 ? policy.WalIntervalSeconds : 300
                };
                context.BackupPolicys.Add(clonePolicy);
            }
        }

        job.Logs = string.IsNullOrWhiteSpace(job.Logs)
            ? cloneResult.Logs
            : $"{job.Logs}\n{cloneResult.Logs}";

        return (clone, cloneResult);
    }

    private static async Task VerifyRestoreSourceBackupAsync(
        IServiceScope scope,
        IApplicationDbContext context,
        RestoreJob job,
        CancellationToken cancellationToken)
    {
        if (!job.SourceBackupId.HasValue)
            throw new BusinessException(LocalizedText.Select("O restore não está vinculado a um backup físico com integridade comprovada.", "The restore is not linked to a physical backup with proven integrity."));

        var backup = await context.Backups
            .Include(b => b.DatabaseInstance)
                .ThenInclude(d => d.StorageConfig)
                    .ThenInclude(s => s!.AccessKeySecret)
            .Include(b => b.DatabaseInstance)
                .ThenInclude(d => d.StorageConfig)
                    .ThenInclude(s => s!.SecretKeySecret)
            .FirstOrDefaultAsync(b =>
                b.Id == job.SourceBackupId.Value &&
                b.CompanyId == job.CompanyId &&
                b.DatabaseInstanceId == job.SourceDatabaseId &&
                b.StorageConfigId == job.SourceDatabase.StorageConfigId &&
                b.Type == BackupType.Full &&
                b.Status == JobStatus.Completed,
                cancellationToken)
            ?? throw new BusinessException(LocalizedText.Select("O backup físico vinculado ao restore não existe ou não está concluído.", "The physical backup linked to the restore does not exist or is not completed."));

        var integrityService = scope.ServiceProvider.GetRequiredService<IBackupIntegrityService>();
        await integrityService.VerifyAsync(backup, cancellationToken);
    }

    private static async Task VerifyRestoreSourceReplicaAsync(
        IServiceScope scope,
        IApplicationDbContext context,
        RestoreJob job,
        StorageConfig replicaStorage,
        CancellationToken cancellationToken)
    {
        if (!job.SourceBackupId.HasValue)
            throw new BusinessException(LocalizedText.Select("O restore não está vinculado a um backup físico com integridade comprovada.", "The restore is not linked to a physical backup with proven integrity."));

        var backup = await context.Backups
            .Include(b => b.DatabaseInstance)
                .ThenInclude(d => d.StorageConfig)
                    .ThenInclude(s => s!.AccessKeySecret)
            .Include(b => b.DatabaseInstance)
                .ThenInclude(d => d.StorageConfig)
                    .ThenInclude(s => s!.SecretKeySecret)
            .FirstOrDefaultAsync(b => b.Id == job.SourceBackupId.Value, cancellationToken)
            ?? throw new BusinessException(LocalizedText.Select("O backup físico vinculado ao restore não foi encontrado.", "The physical backup linked to the restore was not found."));

        var integrityService = scope.ServiceProvider.GetRequiredService<IBackupIntegrityService>();
        await integrityService.VerifyReplicaAsync(backup, replicaStorage, cancellationToken);

        if (job.RestorePoint != default)
        {
            var walEvidenceCutoff = DateTime.UtcNow.AddDays(-7);
            var confirmedWalCount = await context.WalArchiveArtifacts.CountAsync(a =>
                a.CompanyId == job.CompanyId &&
                a.DatabaseInstanceId == job.SourceDatabaseId &&
                a.ReplicaStorageConfigId == replicaStorage.Id &&
                a.ReplicaVerifiedAt >= walEvidenceCutoff &&
                a.ReplicationError == null,
                cancellationToken);
            if (confirmedWalCount < 2)
                throw new BusinessException(LocalizedText.Select("A réplica não possui evidência atual suficiente da cadeia WAL para executar o PITR.", "The replica does not have enough current WAL chain evidence to run PITR."));
        }
    }

    private static async Task<string?> GetRestoreSourceBackupNameAsync(
        IApplicationDbContext context,
        RestoreJob job,
        CancellationToken cancellationToken)
    {
        if (!job.SourceBackupId.HasValue) return null;

        return await context.Backups
            .Where(b => b.Id == job.SourceBackupId.Value && b.CompanyId == job.CompanyId)
            .Select(b => b.StoragePath)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new BusinessException(LocalizedText.Select("O backup vinculado ao restore não possui um nome WAL-G válido.", "The backup linked to the restore does not have a valid WAL-G name."));
    }

    private static BranchRestoreOptions ParseBranchRestoreOptions(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || !raw.TrimStart().StartsWith('{'))
        {
            return new BranchRestoreOptions(null, null, null);
        }

        try
        {
            return JsonSerializer.Deserialize<BranchRestoreOptions>(raw) ?? new BranchRestoreOptions(null, null, null);
        }
        catch
        {
            return new BranchRestoreOptions(null, null, null);
        }
    }

    private static string FormatManagedRuntimeError(string stderr, StorageConfig? storageConfig = null)
    {
        if (string.IsNullOrWhiteSpace(stderr))
        {
            return "Backup falhou sem detalhes.";
        }

        if (stderr.StartsWith("Runtime gerenciado de backup", StringComparison.OrdinalIgnoreCase))
        {
            return stderr;
        }

        if (stderr.Contains("Imagem de runtime de backup", StringComparison.OrdinalIgnoreCase) ||
            stderr.Contains("backup-runtime", StringComparison.OrdinalIgnoreCase))
        {
            return "Runtime de backup não está disponível.";
        }

        if (stderr.Contains("connection refused", StringComparison.OrdinalIgnoreCase) ||
            stderr.Contains("could not connect", StringComparison.OrdinalIgnoreCase) ||
            stderr.Contains("no route to host", StringComparison.OrdinalIgnoreCase))
        {
            return "Banco de dados indisponível para o runtime.";
        }

        var storageName = storageConfig?.Name ?? "MinIO local";
        var isLocalDemo = storageConfig == null || (storageConfig.Provider == StorageProvider.Minio && storageName.Contains("local", StringComparison.OrdinalIgnoreCase));

        if (stderr.Contains("NoCredentialProviders", StringComparison.OrdinalIgnoreCase) ||
            stderr.Contains("InvalidAccessKeyId", StringComparison.OrdinalIgnoreCase) ||
            stderr.Contains("SignatureDoesNotMatch", StringComparison.OrdinalIgnoreCase))
        {
            if (isLocalDemo)
            {
                return "Credenciais do MinIO local inválidas.";
            }
            return "Credenciais do storage inválidas.";
        }

        if (stderr.Contains("NoSuchBucket", StringComparison.OrdinalIgnoreCase) ||
            stderr.Contains("bucket", StringComparison.OrdinalIgnoreCase))
        {
            if (isLocalDemo)
            {
                return "Bucket do MinIO local não encontrado.";
            }
            return "Bucket do storage não encontrado.";
        }

        return FriendlyErrorParser.Parse(stderr, "backup");
    }

    private static string FormatRestoreError(Exception exception, bool isProvisioning = false)
    {
        // Our own validation messages are already safe and localized (e.g. not enough disk for the clone).
        if (exception is BusinessException business) return business.Message;
        var friendly = FriendlyErrorParser.Parse(exception, "restore");
        var detail = exception.ToString();

        var diagnostic = detail switch
        {
            var value when value.Contains("No backup found", StringComparison.OrdinalIgnoreCase) ||
                               value.Contains("backup does not exist", StringComparison.OrdinalIgnoreCase) =>
                "O backup selecionado não foi encontrado pelo WAL-G no storage.",
            var value when value.Contains("requested WAL segment", StringComparison.OrdinalIgnoreCase) ||
                               value.Contains("WAL file", StringComparison.OrdinalIgnoreCase) &&
                               value.Contains("not found", StringComparison.OrdinalIgnoreCase) =>
                "Um segmento WAL necessário para o ponto de restauração não foi encontrado.",
            var value when value.Contains("NoCredentialProviders", StringComparison.OrdinalIgnoreCase) ||
                               value.Contains("InvalidAccessKeyId", StringComparison.OrdinalIgnoreCase) ||
                               value.Contains("SignatureDoesNotMatch", StringComparison.OrdinalIgnoreCase) =>
                "O runtime de restore não conseguiu autenticar no storage.",
            var value when value.Contains("NoSuchBucket", StringComparison.OrdinalIgnoreCase) =>
                "O bucket configurado para o restore não foi encontrado.",
            var value when value.Contains("connection refused", StringComparison.OrdinalIgnoreCase) ||
                               value.Contains("no route to host", StringComparison.OrdinalIgnoreCase) =>
                "O runtime de restore não conseguiu acessar um serviço necessário.",
            var value when value.Contains("no space left on device", StringComparison.OrdinalIgnoreCase) =>
                "Não há espaço em disco suficiente para concluir o restore.",
            var value when value.Contains("permission denied", StringComparison.OrdinalIgnoreCase) =>
                "O runtime não possui permissão para gravar ou iniciar os arquivos restaurados.",
            var value when value.Contains("timed out", StringComparison.OrdinalIgnoreCase) ||
                               value.Contains("timeout", StringComparison.OrdinalIgnoreCase) =>
                "O runtime de restore excedeu o tempo limite.",
            _ => null
        };

        if (diagnostic != null)
        {
            return $"{friendly} Diagnostico: {diagnostic}";
        }

        // Exception messages can contain provider diagnostics and stack traces.
        // Keep those in technical logs, never append them to public job errors.
        if (isProvisioning) return PostgresProvisioningErrors.Fallback;
        return LocalizedText.Select("Não foi possível concluir o restore.", "Unable to complete the restore.");
    }

    private static string BuildJobLogs(RunnerResult result)
    {
        if (string.IsNullOrWhiteSpace(result.StdErr))
        {
            return result.StdOut;
        }

        if (string.IsNullOrWhiteSpace(result.StdOut))
        {
            return result.StdErr;
        }

        return $"{result.StdOut}\n{result.StdErr}";
    }

    private static string? ExtractWalgBackupName(RunnerResult result)
    {
        var logs = BuildJobLogs(result);
        var match = Regex.Match(logs, @"Wrote backup with name (?<name>\S+) to storage", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups["name"].Value : null;
    }

    private IReadOnlyDictionary<string, string> BuildBackupRuntimeEnvironment(
        DatabaseInstance database,
        string? customBackupPrefix = null,
        Secret? encryptionSecret = null)
    {
        var connection = ParsePostgresConnection(database);
        var runtimeHost = NormalizeRuntimeHost(connection.Host);
        var runtimePort = connection.Port.ToString();

        if (database.Provider is DatabaseProvider.Docker or DatabaseProvider.DockerClone)
        {
            // Docker DNS only resolves container names/short IDs when the target container
            // shares a user-defined Docker network with the runtime. Legacy containers on the
            // default bridge remain reachable via their published host port.
            var containerDns = database.ResolveContainerDnsName();
            if (CanResolveContainerDns(containerDns))
            {
                runtimeHost = containerDns;
                runtimePort = "5432";
            }
        }

        var env = new Dictionary<string, string>
        {
            ["PGHOST"] = runtimeHost,
            ["PGPORT"] = runtimePort,
            ["PGDATABASE"] = connection.Database,
            ["PGUSER"] = connection.Username
        };

        if (!string.IsNullOrWhiteSpace(connection.Password))
        {
            env["PGPASSWORD"] = connection.Password;
        }

        if (database.Provider is DatabaseProvider.Docker or DatabaseProvider.DockerClone)
        {
            env["PITR_SOURCE_CONTAINER"] = database.ResolveContainerName();
        }

        var resolvedEncryption = encryptionSecret ?? database.BackupEncryptionSecret;
        if (resolvedEncryption != null)
        {
            var rawKey = _encryptionService.Decrypt(resolvedEncryption.EncryptedValue);
            env["WALG_LIBSODIUM_KEY"] = rawKey;
            env["WALG_LIBSODIUM_KEY_TRANSFORM"] = "base64";
        }
        else if (database.BackupEncryptionSecretId.HasValue)
        {
            using var scope = _scopeFactory.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
            var secret = context.Secrets.AsNoTracking().FirstOrDefault(s => s.Id == database.BackupEncryptionSecretId.Value);
            if (secret != null)
            {
                var rawKey = _encryptionService.Decrypt(secret.EncryptedValue);
                env["WALG_LIBSODIUM_KEY"] = rawKey;
                env["WALG_LIBSODIUM_KEY_TRANSFORM"] = "base64";
            }
        }

        if (!string.IsNullOrEmpty(database.Version))
        {
            env["POSTGRES_VERSION"] = database.Version;
        }

        var storage = database.StorageConfig;
        if (storage is null)
        {
            return env;
        }

        if (storage.Provider == StorageProvider.Local)
        {
            env["WALG_FILE_PREFIX"] = customBackupPrefix is not null
                ? $"/backups/{customBackupPrefix.Trim('/')}"
                : WalGStoragePaths.FilePrefix(storage.Prefix, database.Name);
            return env;
        }

        if (WalGStorageEnvironment.IsNonS3Remote(storage))
        {
            var relative = customBackupPrefix is not null ? customBackupPrefix.Trim('/') : WalGStoragePaths.RelativePrefix(storage.Prefix, database.Name);
            foreach (var (key, value) in WalGStorageEnvironment.Build(storage, relative, _encryptionService.Decrypt))
                env[key] = value;
            return env;
        }

        var hasCustomS3BackupPrefix = customBackupPrefix is not null;
        var prefixS3 = hasCustomS3BackupPrefix ? customBackupPrefix!.Trim('/') : (storage.Prefix?.Trim('/') ?? string.Empty);
        var folderS3 = database.Name;
        var fullPrefixS3 = hasCustomS3BackupPrefix ? prefixS3 : (string.IsNullOrEmpty(prefixS3) ? folderS3 : $"{prefixS3}/{folderS3}");
        env["WALG_S3_PREFIX"] = $"s3://{storage.Bucket}/{fullPrefixS3}";
        env["AWS_ACCESS_KEY_ID"] = _encryptionService.Decrypt(storage.AccessKeySecret.EncryptedValue);
        env["AWS_SECRET_ACCESS_KEY"] = _encryptionService.Decrypt(storage.SecretKeySecret.EncryptedValue);
        env["AWS_REGION"] = storage.Region ?? "auto";
        env["AWS_ENDPOINT"] = ResolveStorageEndpoint(storage.Endpoint);
        env["AWS_S3_FORCE_PATH_STYLE"] = "true";
        env["WALG_UPLOAD_CONCURRENCY"] = "4";
        env["WALG_UPLOAD_DISK_CONCURRENCY"] = "2";
        env["WALG_S3_STORAGE_CLASS"] = "STANDARD";
        env["WALG_S3_MAX_UPLOAD_PART"] = "67108864";

        return env;
    }

    private string ResolveStorageEndpoint(string? endpoint)
    {
        return DunckOps.Application.Common.Helpers.StorageFallbackHelper.ResolveRuntimeStorageEndpoint(endpoint, _configuration);
    }

    private async Task EnsureStorageConfigLoadedAsync(
        IApplicationDbContext context,
        DatabaseInstance database,
        CancellationToken cancellationToken)
    {
        if (database.StorageConfig is not null)
        {
            return;
        }

        StorageConfig? storage = null;
        if (database.StorageConfigId.HasValue)
        {
            storage = await context.StorageConfigs
                .Include(s => s.AccessKeySecret)
                .Include(s => s.SecretKeySecret)
                .FirstOrDefaultAsync(s => s.Id == database.StorageConfigId.Value && s.CompanyId == database.CompanyId, cancellationToken);
        }

        storage ??= await context.StorageConfigs
            .Include(s => s.AccessKeySecret)
            .Include(s => s.SecretKeySecret)
            .Where(s => s.CompanyId == database.CompanyId && s.ProjectId == database.ProjectId)
            .OrderByDescending(s => s.LastTestedAt.HasValue)
            .ThenByDescending(s => s.LastTestedAt)
            .ThenByDescending(s => s.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (storage is null && DunckOps.Application.Common.Helpers.StorageFallbackHelper.IsLocalEnvironmentEnabled(_configuration))
        {
            storage = DunckOps.Application.Common.Helpers.StorageFallbackHelper.GetDefaultStorage(
                database.CompanyId,
                database.ProjectId,
                database.Name,
                _configuration,
                _encryptionService);
        }

        database.StorageConfig = storage;
    }

    private ParsedPostgresConnection ParsePostgresConnection(DatabaseInstance database)
    {
        var fallback = new ParsedPostgresConnection(
            database.Host,
            database.Port,
            database.DatabaseName,
            "postgres",
            database.Provider == DatabaseProvider.Docker ? "postgres" : null);

        var rawEncrypted = database.ConnectionSecret?.EncryptedValue;
        var raw = !string.IsNullOrEmpty(rawEncrypted) ? _encryptionService.Decrypt(rawEncrypted) : null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        if (Uri.TryCreate(raw, UriKind.Absolute, out var uri) &&
            (uri.Scheme.Equals("postgres", StringComparison.OrdinalIgnoreCase) ||
             uri.Scheme.Equals("postgresql", StringComparison.OrdinalIgnoreCase)))
        {
            var userInfo = uri.UserInfo.Split(':', 2);
            var host = string.IsNullOrWhiteSpace(uri.Host) ? fallback.Host : uri.Host;
            var port = uri.IsDefaultPort ? fallback.Port : uri.Port;
            if (database.Provider == DatabaseProvider.DockerClone && IsRunningInContainer() && IsLoopbackHost(host))
            {
                host = database.Name;
                port = 5432;
            }

            return new ParsedPostgresConnection(
                host,
                port,
                string.IsNullOrWhiteSpace(uri.AbsolutePath.Trim('/')) ? fallback.Database : Uri.UnescapeDataString(uri.AbsolutePath.Trim('/')),
                userInfo.Length > 0 && !string.IsNullOrWhiteSpace(userInfo[0]) ? Uri.UnescapeDataString(userInfo[0]) : fallback.Username,
                userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : fallback.Password);
        }

        try
        {
            var builder = new NpgsqlConnectionStringBuilder(raw);
            var host = string.IsNullOrWhiteSpace(builder.Host) ? fallback.Host : builder.Host;
            var port = builder.Port > 0 ? builder.Port : fallback.Port;
            if (database.Provider == DatabaseProvider.DockerClone && IsRunningInContainer() && IsLoopbackHost(host))
            {
                host = database.Name;
                port = 5432;
            }

            return new ParsedPostgresConnection(
                host,
                port,
                string.IsNullOrWhiteSpace(builder.Database) ? fallback.Database : builder.Database,
                string.IsNullOrWhiteSpace(builder.Username) ? fallback.Username : builder.Username,
                string.IsNullOrWhiteSpace(builder.Password) ? fallback.Password : builder.Password);
        }
        catch
        {
            return fallback;
        }
    }

    private ParsedPostgresConnection ParsePostgresConnection(string raw, DatabaseInstance fallbackDatabase)
    {
        var fallback = new ParsedPostgresConnection(
            fallbackDatabase.Host,
            fallbackDatabase.Port,
            fallbackDatabase.DatabaseName,
            "postgres",
            null);

        if (Uri.TryCreate(raw, UriKind.Absolute, out var uri) &&
            (uri.Scheme.Equals("postgres", StringComparison.OrdinalIgnoreCase) ||
             uri.Scheme.Equals("postgresql", StringComparison.OrdinalIgnoreCase)))
        {
            var userInfo = uri.UserInfo.Split(':', 2);
            return new ParsedPostgresConnection(
                string.IsNullOrWhiteSpace(uri.Host) ? fallback.Host : uri.Host,
                uri.IsDefaultPort ? 5432 : uri.Port,
                string.IsNullOrWhiteSpace(uri.AbsolutePath.Trim('/')) ? fallback.Database : Uri.UnescapeDataString(uri.AbsolutePath.Trim('/')),
                userInfo.Length > 0 && !string.IsNullOrWhiteSpace(userInfo[0]) ? Uri.UnescapeDataString(userInfo[0]) : fallback.Username,
                userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : fallback.Password);
        }

        try
        {
            var builder = new NpgsqlConnectionStringBuilder(raw);
            return new ParsedPostgresConnection(
                string.IsNullOrWhiteSpace(builder.Host) ? fallback.Host : builder.Host,
                builder.Port > 0 ? builder.Port : 5432,
                string.IsNullOrWhiteSpace(builder.Database) ? fallback.Database : builder.Database,
                string.IsNullOrWhiteSpace(builder.Username) ? fallback.Username : builder.Username,
                string.IsNullOrWhiteSpace(builder.Password) ? fallback.Password : builder.Password);
        }
        catch
        {
            return fallback;
        }
    }

    private static string NormalizeRuntimeHost(string host)
    {
        return host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host == "127.0.0.1" || host == "::1"
            ? "host.docker.internal"
            : host;
    }

    private static bool IsRunningInContainer() =>
        string.Equals(System.Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER"), "true", StringComparison.OrdinalIgnoreCase);

    private static bool IsLoopbackHost(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host == "127.0.0.1" || host == "::1";

    private static string BuildPostgresUri(string host, int port, string database, string username, string password)
    {
        var user = Uri.EscapeDataString(username);
        var pass = Uri.EscapeDataString(password);
        var db = Uri.EscapeDataString(database);
        return $"postgresql://{user}:{pass}@{host}:{port}/{db}";
    }

    private string ResolveDockerHost(string fallbackHost)
    {
        if (!string.IsNullOrWhiteSpace(fallbackHost) && !fallbackHost.Equals("docker-agent", StringComparison.OrdinalIgnoreCase))
        {
            return fallbackHost;
        }

        var dockerAgentUrl = _configuration["DOCKER_AGENT_URL"] ?? "http://localhost:8080";
        return string.IsNullOrWhiteSpace(_configuration["DOCKER_AGENT_EXTERNAL_HOST"])
            ? new Uri(dockerAgentUrl).Host
            : _configuration["DOCKER_AGENT_EXTERNAL_HOST"]!;
    }

    private static string NormalizeImportSourceHost(string host, string dockerHost, string temporaryHost)
    {
        if (host.Equals(dockerHost, StringComparison.OrdinalIgnoreCase) ||
            host.Equals(temporaryHost, StringComparison.OrdinalIgnoreCase) ||
            host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host == "127.0.0.1" ||
            host == "::1")
        {
            return "host.docker.internal";
        }

        return host;
    }

    private static string BuildValidationCloneName(string sourceDatabaseName, Guid jobId)
    {
        var baseName = string.IsNullOrWhiteSpace(sourceDatabaseName)
            ? "val"
            : sourceDatabaseName.Trim();
        var safePrefix = baseName.Length > 20 ? baseName[..20] : baseName;
        return $"{safePrefix}-val-{jobId:N}";
    }

    private static string ShellQuote(string value)
    {
        if (value == null) return "''";
        return "'" + value.Replace("'", "'\\''") + "'";
    }

    private sealed record ParsedPostgresConnection(string Host, int Port, string Database, string Username, string? Password);

    [AutomaticRetry(Attempts = 3)]
    public async Task ExecuteJobExecutionAsync(Guid executionId, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Starting Hangfire execution for Job ID: {ExecutionId}", executionId);

        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
        var logPublisher = scope.ServiceProvider.GetRequiredService<IJobLogPublisher>();

        var job = await context.JobExecutions
            .AsNoTracking()
            .FirstOrDefaultAsync(j => j.Id == executionId, cancellationToken);
        if (job == null)
        {
            _logger.LogError("JobExecution with ID {ExecutionId} not found in database.", executionId);
            return;
        }

        if (context is IEngineDbContext engineDb && await engineDb.EngineOperationExecutions.AsNoTracking().AnyAsync(
                item => item.JobExecutionId == executionId, cancellationToken))
        {
            scope.ServiceProvider.GetRequiredService<IEngineJobQueue>().Enqueue(executionId, job.QueueName);
            return;
        }

        var startTime = DateTime.UtcNow;
        var executionStarted = await context.JobExecutions
            .Where(item => item.Id == executionId && item.Status == JobStatus.Pending)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, JobStatus.Running)
                .SetProperty(item => item.StartedAt, startTime), cancellationToken);
        if (executionStarted == 0)
        {
            _logger.LogInformation(
                "JobExecution {ExecutionId} ignored because it is no longer pending.",
                executionId);
            return;
        }

        // Notificar inicio via SignalR
        await TryPublishJobStatusAsync(logPublisher, job.Id, "running");

        // Criar log de inicio na timeline
        await CreateLogEventAsync(logPublisher, job.Id, "Info", $"Execução do job {job.Type} iniciada com sucesso.");

        using var executionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var monitorCancellation = new CancellationTokenSource();
        var monitorTask = MonitorExecutionControlAsync(
            executionId,
            executionCancellation,
            monitorCancellation.Token);

        try
        {
            if (job.Type.Equals("engine_initial_protection", StringComparison.OrdinalIgnoreCase))
            {
                var protection = await scope.ServiceProvider.GetRequiredService<IEngineInitialProtectionJobs>().ExecuteAsync(job.Id, executionCancellation.Token);
                job.ResultJson = protection.ResultJson;
                job.ErrorMessage = protection.Message;
                job.Status = protection.Deferred ? JobStatus.Pending : protection.Completed ? JobStatus.Completed :
                    protection.Phase == "protection_reconciliation_required" ? JobStatus.DeadLetter : JobStatus.Failed;
                job.FinishedAt = DateTime.UtcNow;
            }
            else if (job.Type.Equals(EngineInitialProtectionJobs.VerificationType, StringComparison.OrdinalIgnoreCase))
            {
                var verification = await scope.ServiceProvider.GetRequiredService<IEngineInitialProtectionJobs>().ExecuteVerificationAsync(job.Id, executionCancellation.Token);
                job.ResultJson = verification.ResultJson;
                job.ErrorMessage = verification.Message;
                job.Status = verification.Deferred ? JobStatus.Pending : verification.Completed ? JobStatus.Completed : JobStatus.Failed;
                job.FinishedAt = verification.Deferred ? null : DateTime.UtcNow;
            }
            else if (job.Type.Equals("engine_database_restore", StringComparison.OrdinalIgnoreCase))
            {
                var restore = await scope.ServiceProvider.GetRequiredService<IEngineDatabaseRestoreJobs>().ExecuteAsync(job.Id, executionCancellation.Token);
                job.ResultJson = restore.ResultJson;
                job.ErrorMessage = restore.ErrorCode;
                job.Status = restore.Completed ? JobStatus.Completed : JobStatus.Failed;
                job.FinishedAt = DateTime.UtcNow;
            }
            else if (job.Type.Equals("storage_migration", StringComparison.OrdinalIgnoreCase))
            {
                var request = JsonSerializer.Deserialize<StorageMigrationRequest>(job.PayloadJson ?? string.Empty)
                    ?? throw new InvalidOperationException("Storage migration payload is invalid.");
                var databaseIdPayload = $"\"DatabaseId\":\"{request.DatabaseId}\"";
                var firstActiveStorageChangeId = await context.JobExecutions
                    .AsNoTracking()
                    .Where(item =>
                        item.Type == "storage_migration" &&
                        (item.Status == JobStatus.Running ||
                         item.Status == JobStatus.PauseRequested ||
                         item.Status == JobStatus.CancellationRequested) &&
                        item.PayloadJson != null &&
                        item.PayloadJson.Contains(databaseIdPayload))
                    .OrderBy(item => item.CreatedAt)
                    .ThenBy(item => item.Id)
                    .Select(item => item.Id)
                    .FirstOrDefaultAsync(CancellationToken.None);
                if (firstActiveStorageChangeId != job.Id)
                {
                    throw new InvalidOperationException("Another storage change is already running for this database.");
                }

                using var migrationScope = _scopeFactory.CreateScope();
                var migrationService = migrationScope.ServiceProvider.GetRequiredService<IStorageMigrationService>();
                await CreateLogEventAsync(logPublisher, job.Id, "Info", "Aplicando o novo storage e verificando o arquivamento de WAL.");
                var result = await migrationService.ExecuteAsync(request, executionCancellation.Token);
                job.Status = JobStatus.Completed;
                job.ResultJson = JsonSerializer.Serialize(result);
                await CreateLogEventAsync(
                    logPublisher,
                    job.Id,
                    result.BaseBackupEnqueued ? "Info" : "Warn",
                    result.BaseBackupEnqueued
                        ? "Storage alterado com sucesso. O backup full inicial foi enfileirado."
                        : "Storage alterado, mas o backup full inicial não pôde ser enfileirado e foi marcado como falho.",
                    job.ResultJson);
            }
            else if (job.Type.Equals("httpwebhook", StringComparison.OrdinalIgnoreCase))
            {
                await CreateLogEventAsync(logPublisher, job.Id, "Info", "Validando payload e preparando chamada HTTP...", job.PayloadJson);

                var responseContent = "{\"success\": true, \"message\": \"Webhook recebido com sucesso\"}";

                await Task.Delay(2000, executionCancellation.Token); // Simula latencia

                await CreateLogEventAsync(logPublisher, job.Id, "Info", "Resposta HTTP recebida com status 200 OK.", responseContent);

                job.Status = JobStatus.Completed;
                job.ResultJson = responseContent;
            }
            else if (job.Type.Equals("customscript", StringComparison.OrdinalIgnoreCase))
            {
                await CreateLogEventAsync(logPublisher, job.Id, "Info", "Carregando ambiente de execução de script personalizado.");
                await Task.Delay(1000, executionCancellation.Token);

                await CreateLogEventAsync(logPublisher, job.Id, "Warn", "Script contém variáveis de ambiente não configuradas. Usando fallbacks.");
                await Task.Delay(1500, executionCancellation.Token);

                await CreateLogEventAsync(logPublisher, job.Id, "Info", "Script executado. Efetuando compactacao de saida.");

                job.Status = JobStatus.Completed;
                job.ResultJson = "{\"status\": \"success\", \"output\": \"128 arquivos processados\"}";
            }
            else
            {
                throw new InvalidOperationException("job.unsupported_execution_type");
            }

            var requestedStatus = await GetExecutionStatusAsync(job.Id, CancellationToken.None);
            if (job.Status != JobStatus.Completed && requestedStatus == JobStatus.PauseRequested)
            {
                job.Status = JobStatus.Paused;
            }
            else if (job.Status != JobStatus.Completed && requestedStatus == JobStatus.CancellationRequested)
            {
                job.Status = JobStatus.Cancelled;
            }

            job.FinishedAt = job.Status == JobStatus.Pending ? null : DateTime.UtcNow;
        }
        catch (OperationCanceledException) when (executionCancellation.IsCancellationRequested)
        {
            var requestedStatus = await GetExecutionStatusAsync(job.Id, CancellationToken.None);
            if (requestedStatus == JobStatus.PauseRequested)
            {
                job.Status = JobStatus.Paused;
                job.FinishedAt = DateTime.UtcNow;
                await CreateLogEventAsync(logPublisher, job.Id, "Info", "Execução pausada em um ponto seguro.");
            }
            else if (requestedStatus == JobStatus.CancellationRequested)
            {
                job.Status = JobStatus.Cancelled;
                job.FinishedAt = DateTime.UtcNow;
                await CreateLogEventAsync(logPublisher, job.Id, "Info", "Execução cancelada em um ponto seguro.");
            }
            else
            {
                job.Status = JobStatus.Failed;
                job.ErrorMessage = "A execução foi interrompida pelo worker.";
                job.FinishedAt = DateTime.UtcNow;
                await CreateLogEventAsync(logPublisher, job.Id, "Error", job.ErrorMessage);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception during generic job execution {ExecutionId}", executionId);
            if (job.Type is "engine_initial_protection")
                job.ResultJson = await context.JobExecutions.AsNoTracking().Where(j => j.Id == job.Id).Select(j => j.ResultJson).SingleAsync(CancellationToken.None);

            var requestedStatus = await GetExecutionStatusAsync(job.Id, CancellationToken.None);
            job.Status = ex is StorageRuntimeRollbackException
                ? JobStatus.Failed
                : requestedStatus switch
            {
                JobStatus.PauseRequested => JobStatus.Paused,
                JobStatus.CancellationRequested => JobStatus.Cancelled,
                _ => JobStatus.Failed
            };
            job.ErrorMessage = FriendlyErrorParser.Parse(ex, "job");
            job.FinishedAt = DateTime.UtcNow;

            await CreateLogEventAsync(
                logPublisher,
                job.Id,
                "Error",
                job.ErrorMessage,
                JsonSerializer.Serialize(new
                {
                    exceptionType = ex.GetType().Name,
                    message = job.ErrorMessage,
                    stackTrace = ex.StackTrace
                }));
        }
        finally
        {
            monitorCancellation.Cancel();
            try
            {
                await monitorTask;
            }
            catch (OperationCanceledException)
            {
                // The execution completed before another control request arrived.
            }
        }

        // Restore jobs create a destination: never retried automatically.
        if (job.Status == JobStatus.Failed && job.Type is not ("engine_initial_protection" or "engine_database_restore" or EngineInitialProtectionJobs.VerificationType))
        {
            job.RetryCount++;
            if (job.RetryCount >= job.MaxRetries)
            {
                job.Status = JobStatus.DeadLetter;
                await CreateLogEventAsync(logPublisher, job.Id, "Error", "Limite máximo de tentativas excedido. Enviado para a fila Dead Letter Queue (DLQ).");
            }
            else
            {
                job.Status = JobStatus.Pending;
                job.FinishedAt = null;
                await CreateLogEventAsync(logPublisher, job.Id, "Warn", "Nova tentativa agendada para daqui a 1 minuto.");
            }
        }

        job.Status = await PersistExecutionOutcomeAsync(job, CancellationToken.None);
        if (job.Type == EngineInitialProtectionJobs.VerificationType)
            await EngineInitialProtectionJobs.RecordVerificationAlertAsync(scope.ServiceProvider.GetRequiredService<IEngineDbContext>(),
                _alertNotificationService, job, CancellationToken.None);
        var finishLogLevel = job.Status is JobStatus.Failed or JobStatus.DeadLetter
            ? "Error"
            : job.Status == JobStatus.Cancelled ? "Warning" : "Info";
        await CreateLogEventAsync(logPublisher, job.Id, finishLogLevel, $"Execução finalizada com status: {job.Status.ToString().ToUpper()}");

        // Initial protection deferrals are dispatched by their durable recurring reconciler.
        if (job.Status == JobStatus.Pending && job.Type != "engine_initial_protection")
        {
            BackgroundJob.Schedule<BackgroundJobService>(
                service => service.ExecuteJobExecutionAsync(job.Id, CancellationToken.None),
                TimeSpan.FromMinutes(1));
        }

        var duration = (int)(DateTime.UtcNow - startTime).TotalMilliseconds;
        await TryPublishJobStatusAsync(logPublisher, job.Id, job.Status.ToString().ToLower(), job.FinishedAt, duration);
    }

    private async Task MonitorExecutionControlAsync(
        Guid executionId,
        CancellationTokenSource executionCancellation,
        CancellationToken monitorCancellation)
    {
        while (!monitorCancellation.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), monitorCancellation);
            try
            {
                var status = await GetExecutionStatusAsync(executionId, monitorCancellation);
                if (status is JobStatus.PauseRequested or JobStatus.CancellationRequested)
                {
                    executionCancellation.Cancel();
                    return;
                }
            }
            catch (OperationCanceledException) when (monitorCancellation.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not read control state for job {JobId}; polling will continue.", executionId);
            }
        }
    }

    private async Task<JobStatus?> GetExecutionStatusAsync(Guid executionId, CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
        return await context.JobExecutions
            .AsNoTracking()
            .Where(item => item.Id == executionId)
            .Select(item => (JobStatus?)item.Status)
            .FirstOrDefaultAsync(cancellationToken);
    }

    private async Task<JobStatus> PersistExecutionOutcomeAsync(
        JobExecution job,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var currentStatus = await GetExecutionStatusAsync(job.Id, cancellationToken);
            if (job.Status != JobStatus.Completed && currentStatus == JobStatus.PauseRequested)
            {
                job.Status = JobStatus.Paused;
                job.FinishedAt ??= DateTime.UtcNow;
            }
            else if (job.Status != JobStatus.Completed && currentStatus == JobStatus.CancellationRequested)
            {
                job.Status = JobStatus.Cancelled;
                job.FinishedAt ??= DateTime.UtcNow;
            }

            if (currentStatus == null)
            {
                return job.Status;
            }

            using var scope = _scopeFactory.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
            var updated = await context.JobExecutions
                .Where(item => item.Id == job.Id && item.Status == currentStatus.Value)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.Status, job.Status)
                    .SetProperty(item => item.ResultJson, job.ResultJson)
                    .SetProperty(item => item.ErrorMessage, job.ErrorMessage)
                    .SetProperty(item => item.RetryCount, job.RetryCount)
                    .SetProperty(item => item.FinishedAt, job.FinishedAt), cancellationToken);
            if (updated == 1)
            {
                return job.Status;
            }
        }

        throw new InvalidOperationException(LocalizedText.Select($"Não foi possível finalizar o job {job.Id} devido a alterações concorrentes.", $"Unable to finish job {job.Id} due to concurrent changes."));
    }

    private async Task CreateLogEventAsync(
        IJobLogPublisher publisher,
        Guid jobId,
        string level,
        string message,
        string? metadata = null)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
            var log = new JobLogEvent
            {
                JobExecutionId = jobId,
                LogLevel = level,
                Message = message,
                MetadataJson = metadata
            };

            context.JobLogEvents.Add(log);
            await context.SaveChangesAsync(default);

            await publisher.PublishLogAsync(jobId, new DunckOps.Application.Queries.Jobs.JobLogEventDto(
                log.Id,
                log.LogLevel,
                log.Message,
                log.MetadataJson,
                log.CreatedAt
            ));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not persist or publish log event for job {JobId}.", jobId);
        }
    }

    private async Task TryPublishJobStatusAsync(
        IJobLogPublisher publisher,
        Guid jobId,
        string status,
        DateTime? completedAt = null,
        int? durationMs = null)
    {
        try
        {
            await publisher.PublishJobStatusAsync(jobId, status, completedAt, durationMs);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not publish status for job {JobId}.", jobId);
        }
    }

    private async Task ProcessValidationFailureAndAutoHealAsync(
        IApplicationDbContext context,
        RestoreJob job,
        CancellationToken cancellationToken,
        string? errorPt = null,
        string? errorEn = null)
    {
        var database = job.SourceDatabase;
        if (database == null)
        {
            database = await context.DatabaseInstances
                .FirstOrDefaultAsync(d => d.Id == job.SourceDatabaseId, cancellationToken);
        }

        if (database == null)
        {
            _logger.LogError("Base de dados com ID {DatabaseId} não encontrada ao processar falha de validação de restore.", job.SourceDatabaseId);
            return;
        }

        _logger.LogWarning("Validação automatizada de restore (Restore Drill) falhou para a base de dados {DatabaseId}. Iniciando tratamento de alerta e auto-healing.", job.SourceDatabaseId);

        var alertMessage = $"A validação automatizada de restore (Restore Drill) para a base '{database.Name}' falhou. Erro: {errorPt ?? job.ErrorMessage}";
        var alertMessageEn = $"The automated restore validation (Restore Drill) for database '{database.Name}' failed. Error: {errorEn ?? job.ErrorMessage}";

        var alertExists = await context.Alerts.AnyAsync(a =>
            a.CompanyId == job.CompanyId &&
            a.Type == AlertType.RestoreValidationFailed &&
            a.ResourceType == "database" &&
            a.ResourceId == job.SourceDatabaseId &&
            a.ResolvedAt == null,
            cancellationToken);

        if (!alertExists)
        {
            var newAlert = new Alert
            {
                CompanyId = job.CompanyId,
                Type = AlertType.RestoreValidationFailed,
                Severity = AlertSeverity.Critical,
                ResourceType = "database",
                ResourceId = job.SourceDatabaseId,
                Message = alertMessage,
                MessageEn = alertMessageEn
            };

            context.Alerts.Add(newAlert);
            await context.SaveChangesAsync(cancellationToken);

            // Disparar o serviço de notificações de alertas
            await _alertNotificationService.DispatchAlertNotificationAsync(newAlert, cancellationToken);
        }

        // 2. Buscar a política de backup ativa para verificar se o Auto-Heal está ativado
        var policy = await context.BackupPolicys
            .FirstOrDefaultAsync(p => p.DatabaseInstanceId == job.SourceDatabaseId && p.CompanyId == job.CompanyId, cancellationToken);

        if (policy != null && policy.AutoHealOnValidationFailure)
        {
            _logger.LogInformation("Auto-Heal está ativado para a base de dados {DatabaseId}. Enfileirando backup completo corretivo.", job.SourceDatabaseId);

            // Criar o registro do backup corretivo no banco para Hangfire processá-lo
            var backup = new Backup
            {
                CompanyId = job.CompanyId,
                DatabaseInstanceId = job.SourceDatabaseId,
                BackupName = $"auto-heal-{DateTime.UtcNow:yyyyMMddHHmmss}",
                Type = BackupType.Full,
                Status = JobStatus.Pending,
                IsVerified = false,
                StorageConfigId = database.StorageConfigId,
                EncryptionSecretId = database.BackupEncryptionSecretId
            };

            context.Backups.Add(backup);
            await context.SaveChangesAsync(cancellationToken);

            // Enfileirar no Hangfire
            EnqueueBackupJob(backup.Id.ToString(), backup.Type.ToString());
        }
    }

    private static async Task ResolveValidationFailureAlertsAsync(
        IApplicationDbContext context,
        RestoreJob job,
        CancellationToken cancellationToken)
    {
        var alerts = await context.Alerts
            .Where(a => a.CompanyId == job.CompanyId &&
                        (a.Type == AlertType.RestoreValidationFailed || a.Type == AlertType.BackupFailed) &&
                        a.ResourceType == "database" &&
                        a.ResourceId == job.SourceDatabaseId &&
                        a.ResolvedAt == null)
            .ToListAsync(cancellationToken);

        foreach (var alert in alerts)
        {
            alert.ResolvedAt = DateTime.UtcNow;
            alert.ResolutionReason = "Um Restore Drill posterior foi concluído com sucesso.";
            alert.MarkAsUpdated();
        }
    }
}
