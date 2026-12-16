using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DunckOps.Application.Jobs;

public class OperationalHealthCheckJob
{
    private static readonly TimeSpan PendingThreshold = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan RunningThreshold = TimeSpan.FromHours(6);
    private static readonly TimeSpan RepeatedFailureWindow = TimeSpan.FromHours(1);
    private static readonly TimeSpan ReplicationStaleThreshold = TimeSpan.FromMinutes(20);

    private readonly IApplicationDbContext _context;
    private readonly IAlertNotificationService _alertNotificationService;
    private readonly ILogger<OperationalHealthCheckJob> _logger;
    private readonly IDockerAgentRunner? _docker;

    public OperationalHealthCheckJob(
        IApplicationDbContext context,
        IAlertNotificationService alertNotificationService,
        ILogger<OperationalHealthCheckJob> logger,
        IDockerAgentRunner? docker = null)
    {
        _context = context;
        _alertNotificationService = alertNotificationService;
        _logger = logger;
        _docker = docker;
    }

    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var companies = await _context.Companies.AsNoTracking()
            .Select(c => c.Id)
            .ToListAsync(cancellationToken);

        var createdAlerts = new List<Alert>();
        var runningContainers = await ListRunningContainersAsync(cancellationToken);

        foreach (var companyId in companies)
        {
            await CheckDatabaseAvailabilityAsync(companyId, runningContainers, createdAlerts, cancellationToken);
            await CheckEngineProtectionAsync(companyId, now, createdAlerts, cancellationToken);
            await CheckBackupJobsAsync(companyId, now, createdAlerts, cancellationToken);
            await CheckRestoreJobsAsync(companyId, now, createdAlerts, cancellationToken);
            await CheckWalArchiverAsync(companyId, now, createdAlerts, cancellationToken);
            await CheckReplicationAsync(companyId, now, createdAlerts, cancellationToken);
        }

        if (createdAlerts.Count > 0)
        {
            await _context.SaveChangesAsync(cancellationToken);

            // Disparar notificações para cada alerta criado
            foreach (var alert in createdAlerts)
            {
                await _alertNotificationService.DispatchAlertNotificationAsync(alert, cancellationToken);
            }
        }
        else
        {
            await _context.SaveChangesAsync(cancellationToken);
        }

        _logger.LogInformation("Operational health check completed for {CompanyCount} companies. Generated {AlertCount} new alerts.", companies.Count, createdAlerts.Count);
    }

    private async Task CheckBackupJobsAsync(Guid companyId, DateTime now, List<Alert> createdAlerts, CancellationToken cancellationToken)
    {
        var pendingCutoff = now.Subtract(PendingThreshold);
        var runningCutoff = now.Subtract(RunningThreshold);
        var failureCutoff = now.Subtract(RepeatedFailureWindow);

        var delayedBackupIds = await _context.Backups.AsNoTracking()
            .Where(b => b.CompanyId == companyId &&
                ((b.Status == JobStatus.Pending && b.CreatedAt < pendingCutoff) ||
                 (b.Status == JobStatus.Running && (b.StartedAt ?? b.CreatedAt) < runningCutoff) ||
                 (b.LockExpiresAt.HasValue && b.LockExpiresAt < now && (b.Status == JobStatus.Pending || b.Status == JobStatus.Running))))
            .Select(b => b.Id)
            .ToListAsync(cancellationToken);
        var alertedBackupIds = await _context.Alerts.AsNoTracking()
            .Where(a => a.CompanyId == companyId &&
                        a.Type == AlertType.JobDelayed &&
                        a.ResourceType == "backup" &&
                        a.ResolvedAt == null &&
                        a.Message.StartsWith("Backup "))
            .Select(a => a.ResourceId)
            .ToListAsync(cancellationToken);
        var delayedBackups = await _context.Backups
            .Where(b => delayedBackupIds.Contains(b.Id) && !alertedBackupIds.Contains(b.Id))
            .OrderBy(b => b.CreatedAt)
            .Take(25)
            .ToListAsync(cancellationToken);

        foreach (var backup in delayedBackups)
        {
            await EnsureAlertAsync(
                companyId,
                AlertType.JobDelayed,
                AlertSeverity.Critical,
                "backup",
                backup.Id,
                $"Backup {backup.BackupName} está atrasado ou com lock expirado. Status atual: {backup.Status}.",
                createdAlerts,
                cancellationToken);
        }
        await ResolveRecoveredAlertsAsync(
            companyId,
            AlertType.JobDelayed,
            "backup",
            "Backup ",
            delayedBackupIds,
            cancellationToken);

        var repeatedFailures = await _context.Backups.AsNoTracking()
            .Where(b => b.CompanyId == companyId && b.Status == JobStatus.Failed && b.CreatedAt >= failureCutoff)
            .GroupBy(b => b.DatabaseInstanceId)
            .Select(g => new { DatabaseId = g.Key, Count = g.Count() })
            .Where(g => g.Count >= 3)
            .ToListAsync(cancellationToken);

        foreach (var failure in repeatedFailures)
        {
            await EnsureAlertAsync(
                companyId,
                AlertType.RepeatedBackupFailures,
                AlertSeverity.Critical,
                "database",
                failure.DatabaseId,
                $"Backup apresentou {failure.Count} falhas na última hora. Verifique os erros de backup, storage, credenciais e conectividade.",
                createdAlerts,
                cancellationToken);
        }
        await ResolveRecoveredAlertsAsync(
            companyId,
            AlertType.RepeatedBackupFailures,
            "database",
            "Backup apresentou",
            repeatedFailures.Select(f => f.DatabaseId),
            cancellationToken);
    }

    private async Task CheckRestoreJobsAsync(Guid companyId, DateTime now, List<Alert> createdAlerts, CancellationToken cancellationToken)
    {
        var pendingCutoff = now.Subtract(PendingThreshold);
        var runningCutoff = now.Subtract(RunningThreshold);
        var failureCutoff = now.Subtract(RepeatedFailureWindow);

        var delayedRestoreIds = await _context.RestoreJobs.AsNoTracking()
            .Where(r => r.CompanyId == companyId &&
                ((r.Status == JobStatus.Pending && r.CreatedAt < pendingCutoff) ||
                 (r.Status == JobStatus.Running && (r.StartedAt ?? r.CreatedAt) < runningCutoff) ||
                 (r.LockExpiresAt.HasValue && r.LockExpiresAt < now && (r.Status == JobStatus.Pending || r.Status == JobStatus.Running))))
            .Select(r => r.Id)
            .ToListAsync(cancellationToken);
        var alertedRestoreIds = await _context.Alerts.AsNoTracking()
            .Where(a => a.CompanyId == companyId &&
                        a.Type == AlertType.JobDelayed &&
                        a.ResourceType == "restore" &&
                        a.ResolvedAt == null &&
                        a.Message.StartsWith("Job de "))
            .Select(a => a.ResourceId)
            .ToListAsync(cancellationToken);
        var delayedRestores = await _context.RestoreJobs
            .Where(r => delayedRestoreIds.Contains(r.Id) && !alertedRestoreIds.Contains(r.Id))
            .OrderBy(r => r.CreatedAt)
            .Take(25)
            .ToListAsync(cancellationToken);

        foreach (var restore in delayedRestores)
        {
            var kind = restore.IsValidation ? "validação de restore" : "restore";
            await EnsureAlertAsync(
                companyId,
                AlertType.JobDelayed,
                AlertSeverity.Critical,
                "restore",
                restore.Id,
                $"Job de {kind} está atrasado ou com lock expirado. Status atual: {restore.Status}.",
                createdAlerts,
                cancellationToken);
        }
        await ResolveRecoveredAlertsAsync(
            companyId,
            AlertType.JobDelayed,
            "restore",
            "Job de ",
            delayedRestoreIds,
            cancellationToken);

        var repeatedFailures = await _context.RestoreJobs.AsNoTracking()
            .Where(r => r.CompanyId == companyId && r.Status == JobStatus.Failed && r.CreatedAt >= failureCutoff)
            .GroupBy(r => r.SourceDatabaseId)
            .Select(g => new { DatabaseId = g.Key, Count = g.Count() })
            .Where(g => g.Count >= 3)
            .ToListAsync(cancellationToken);

        foreach (var failure in repeatedFailures)
        {
            await EnsureAlertAsync(
                companyId,
                AlertType.RepeatedRestoreFailures,
                AlertSeverity.Critical,
                "database",
                failure.DatabaseId,
                $"Restore/validação apresentou {failure.Count} falhas na última hora. Verifique os erros, locks e conectividade.",
                createdAlerts,
                cancellationToken);
        }
        await ResolveRecoveredAlertsAsync(
            companyId,
            AlertType.RepeatedRestoreFailures,
            "database",
            "Restore/validação apresentou",
            repeatedFailures.Select(f => f.DatabaseId),
            cancellationToken);
    }

    private async Task CheckWalArchiverAsync(Guid companyId, DateTime now, List<Alert> createdAlerts, CancellationToken cancellationToken)
    {
        var policies = await _context.BackupPolicys.AsNoTracking()
            .Where(policy => policy.CompanyId == companyId && policy.PitrEnabled && policy.DatabaseInstanceId != null)
            .Select(policy => new { DatabaseId = policy.DatabaseInstanceId!.Value, policy.WalIntervalSeconds })
            .ToListAsync(cancellationToken);

        var databaseIds = policies.Select(policy => policy.DatabaseId).ToList();
        var snapshots = await _context.MetricSnapshots.AsNoTracking()
            .Where(snapshot => snapshot.CompanyId == companyId && databaseIds.Contains(snapshot.DatabaseInstanceId) && snapshot.CollectedAt >= now.AddMinutes(-30))
            .OrderByDescending(snapshot => snapshot.CollectedAt)
            .ToListAsync(cancellationToken);

        var stalledDatabaseIds = new List<Guid>();
        foreach (var policy in policies)
        {
            var databaseSnapshots = snapshots
                .Where(snapshot => snapshot.DatabaseInstanceId == policy.DatabaseId)
                .OrderByDescending(snapshot => snapshot.CollectedAt)
                .Take(2)
                .ToList();
            var latest = databaseSnapshots.FirstOrDefault();
            var previous = databaseSnapshots.Skip(1).FirstOrDefault();
            if (latest == null || previous == null || latest.FailedWalCount <= previous.FailedWalCount || !latest.LastArchivedAt.HasValue)
            {
                continue;
            }

            var target = TimeSpan.FromSeconds(Math.Max(60, policy.WalIntervalSeconds));
            if (now - latest.LastArchivedAt.Value <= target)
            {
                continue;
            }

            stalledDatabaseIds.Add(policy.DatabaseId);
            await EnsureAlertAsync(
                companyId,
                AlertType.WalArchiverStalled,
                AlertSeverity.Critical,
                "database",
                policy.DatabaseId,
                "O arquivador WAL registrou novas falhas e o último WAL confirmado excede o RPO configurado.",
                createdAlerts,
                cancellationToken);
        }

        await ResolveRecoveredAlertsAsync(
            companyId,
            AlertType.WalArchiverStalled,
            "database",
            "O arquivador WAL",
            stalledDatabaseIds,
            cancellationToken);
    }

    private async Task CheckReplicationAsync(Guid companyId, DateTime now, List<Alert> createdAlerts, CancellationToken cancellationToken)
    {
        var databases = await _context.DatabaseInstances
            .AsNoTracking()
            .Include(database => database.StorageConfig)
            .Where(database => database.CompanyId == companyId &&
                               database.StorageConfigId.HasValue &&
                               database.StorageConfig != null &&
                               database.StorageConfig.ReplicationStorageConfigId.HasValue)
            .Select(database => new
            {
                database.Id,
                PrimaryStorageId = database.StorageConfigId!.Value,
                ReplicaStorageId = database.StorageConfig!.ReplicationStorageConfigId!.Value
            })
            .ToListAsync(cancellationToken);
        if (databases.Count == 0) return;

        var databaseIds = databases.Select(database => database.Id).ToList();
        var walArtifacts = await _context.WalArchiveArtifacts
            .AsNoTracking()
            .Where(artifact => artifact.CompanyId == companyId && databaseIds.Contains(artifact.DatabaseInstanceId))
            .Select(artifact => new
            {
                artifact.DatabaseInstanceId,
                artifact.StorageConfigId,
                SourceObservedAt = artifact.ObjectLastModifiedAt,
                artifact.ReplicaStorageConfigId,
                artifact.ReplicaVerifiedAt,
                artifact.ReplicationError
            })
            .ToListAsync(cancellationToken);
        var backupArtifacts = await _context.BackupArtifacts
            .AsNoTracking()
            .Where(artifact => artifact.CompanyId == companyId && databaseIds.Contains(artifact.Backup.DatabaseInstanceId))
            .Select(artifact => new
            {
                DatabaseInstanceId = artifact.Backup.DatabaseInstanceId,
                artifact.StorageConfigId,
                SourceObservedAt = artifact.ChecksumVerifiedAt,
                artifact.ReplicaStorageConfigId,
                artifact.ReplicaVerifiedAt,
                artifact.ReplicationError
            })
            .ToListAsync(cancellationToken);

        var unhealthyDatabaseIds = new List<Guid>();
        foreach (var database in databases)
        {
            var evidence = walArtifacts
                .Where(artifact => artifact.DatabaseInstanceId == database.Id && artifact.StorageConfigId == database.PrimaryStorageId)
                .Select(artifact => new ReplicationEvidence(artifact.SourceObservedAt, artifact.ReplicaStorageConfigId, artifact.ReplicaVerifiedAt, artifact.ReplicationError))
                .Concat(backupArtifacts
                    .Where(artifact => artifact.DatabaseInstanceId == database.Id && artifact.StorageConfigId == database.PrimaryStorageId)
                    .Select(artifact => new ReplicationEvidence(artifact.SourceObservedAt, artifact.ReplicaStorageConfigId, artifact.ReplicaVerifiedAt, artifact.ReplicationError)))
                .ToList();
            var failedCount = evidence.Count(item => !string.IsNullOrWhiteSpace(item.ReplicationError));
            var oldestPendingAt = evidence
                .Where(item => string.IsNullOrWhiteSpace(item.ReplicationError) &&
                               (item.ReplicaStorageConfigId != database.ReplicaStorageId || !item.ReplicaVerifiedAt.HasValue))
                .Select(item => item.SourceObservedAt)
                .DefaultIfEmpty()
                .Min();
            if (failedCount == 0 && (oldestPendingAt == default || now - oldestPendingAt < ReplicationStaleThreshold))
            {
                continue;
            }

            unhealthyDatabaseIds.Add(database.Id);
            var message = failedCount > 0
                ? $"A replicação externa possui {failedCount} artefato(s) com falha. Verifique credenciais, conectividade e o storage secundário."
                : "A replicação externa possui artefatos pendentes há mais de 20 minutos. Verifique o worker e a conectividade com o storage secundário.";
            await EnsureAlertAsync(
                companyId,
                AlertType.ReplicationUnhealthy,
                AlertSeverity.Critical,
                "database",
                database.Id,
                message,
                createdAlerts,
                cancellationToken);
        }

        await ResolveRecoveredAlertsAsync(
            companyId,
            AlertType.ReplicationUnhealthy,
            "database",
            "A replicação externa",
            unhealthyDatabaseIds,
            cancellationToken);
    }

    private async Task<IReadOnlyList<string>?> ListRunningContainersAsync(CancellationToken cancellationToken)
    {
        if (_docker == null) return null;
        try
        {
            var containers = (await _docker.ListContainersAsync(false, cancellationToken)).ToList();
            // The listing includes stopped managed containers; an agent without the state field cannot prove anything.
            if (containers.Any(c => string.IsNullOrEmpty(c.State))) return null;
            return containers.Where(c => c.State == "running")
                .SelectMany(c => new[] { c.Id, c.Name.TrimStart('/') })
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Without a trustworthy listing, never flip a database to unavailable.
            _logger.LogWarning(ex, "Database availability check skipped: Docker Agent listing unavailable.");
            return null;
        }
    }

    // Managed containers on the local agent: reflect a stopped container in the database status and raise an alert.
    private async Task CheckDatabaseAvailabilityAsync(Guid companyId, IReadOnlyList<string>? running, List<Alert> createdAlerts, CancellationToken cancellationToken)
    {
        if (running == null) return;
        var databases = await _context.DatabaseInstances
            .Where(d => d.CompanyId == companyId && d.IsActive && !d.IsTemporary && d.ServerId == null && d.ContainerId != null &&
                (d.Provider == DatabaseProvider.Docker || d.Provider == DatabaseProvider.DockerClone))
            .ToListAsync(cancellationToken);
        var unavailable = new List<Guid>();
        foreach (var database in databases)
        {
            var containerId = database.ContainerId!;
            var isRunning = running.Any(v => v == containerId ||
                v.Length >= 12 && containerId.StartsWith(v, StringComparison.Ordinal) ||
                containerId.Length >= 12 && v.StartsWith(containerId, StringComparison.Ordinal));
            if (isRunning)
            {
                if (database.Status is HealthStatus.Unreachable or HealthStatus.Unknown) database.UpdateStatus(HealthStatus.Healthy);
                continue;
            }
            unavailable.Add(database.Id);
            if (database.Status != HealthStatus.Unreachable) database.UpdateStatus(HealthStatus.Unreachable);
            await EnsureAlertAsync(companyId, AlertType.DatabaseUnavailable, AlertSeverity.Critical, "database", database.Id,
                $"O container do banco '{database.Name}' não está em execução. Backups, coleta de logs e PITR ficam interrompidos até ele voltar.",
                createdAlerts, cancellationToken);
        }
        await ResolveRecoveredAlertsAsync(companyId, AlertType.DatabaseUnavailable, "database", "O container do banco", unavailable, cancellationToken);
    }

    private static readonly TimeSpan ChainRebuildThreshold = TimeSpan.FromMinutes(15);

    // MySQL/MariaDB/MongoDB/Cassandra protection lives in engine_initial_protection jobs (one chain per database).
    private async Task CheckEngineProtectionAsync(Guid companyId, DateTime now, List<Alert> createdAlerts, CancellationToken cancellationToken)
    {
        var jobs = await _context.JobExecutions.AsNoTracking()
            .Where(j => j.CompanyId == companyId && j.Type == "engine_initial_protection" && j.PayloadJson != null)
            .Select(j => new { j.Status, j.PayloadJson, j.ResultJson, j.CreatedAt, j.StartedAt, j.UpdatedAt })
            .ToListAsync(cancellationToken);
        var latest = jobs
            .Select(j => new { Job = j, DatabaseId = DatabaseIdOf(j.PayloadJson) })
            .Where(j => j.DatabaseId.HasValue)
            .GroupBy(j => j.DatabaseId!.Value)
            .Select(g => g.OrderByDescending(j => j.Job.CreatedAt).First())
            .ToList();
        var ids = latest.Select(j => j.DatabaseId!.Value).ToList();
        var names = await _context.DatabaseInstances.AsNoTracking()
            .Where(d => d.CompanyId == companyId && d.IsActive && !d.IsTemporary && ids.Contains(d.Id))
            .ToDictionaryAsync(d => d.Id, d => d.Name, cancellationToken);
        var interrupted = new List<Guid>();
        foreach (var entry in latest)
        {
            if (!names.TryGetValue(entry.DatabaseId!.Value, out var name)) continue;
            var phase = PhaseOf(entry.Job.ResultJson);
            var since = entry.Job.UpdatedAt ?? entry.Job.StartedAt ?? entry.Job.CreatedAt;
            var broken = entry.Job.Status is JobStatus.Failed or JobStatus.DeadLetter
                    ? phase is not ("protection_restore_failed" or "protection_not_consented")
                    : phase == "protection_waiting_for_source" ||
                      phase == "protection_chain_rebuilding" && now - since > ChainRebuildThreshold;
            if (!broken) continue;
            interrupted.Add(entry.DatabaseId.Value);
            await EnsureAlertAsync(companyId, AlertType.PitrCompromised, AlertSeverity.Critical, "database", entry.DatabaseId.Value,
                $"A proteção contínua do banco '{name}' está interrompida. Abra o banco para ver o motivo e as ações disponíveis.",
                createdAlerts, cancellationToken);
        }
        await ResolveRecoveredAlertsAsync(companyId, AlertType.PitrCompromised, "database", "A proteção contínua do banco", interrupted, cancellationToken);
    }

    private static Guid? DatabaseIdOf(string? json) => JsonValue(json, "databaseId", "DatabaseId") is { } text && Guid.TryParse(text, out var id) ? id : null;
    private static string? PhaseOf(string? json) => JsonValue(json, "phase");

    private static string? JsonValue(string? json, params string[] names)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) return null;
            foreach (var name in names)
                if (document.RootElement.TryGetProperty(name, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String)
                    return value.GetString();
        }
        catch (System.Text.Json.JsonException) { }
        return null;
    }

    private async Task EnsureAlertAsync(
        Guid companyId,
        AlertType type,
        AlertSeverity severity,
        string resourceType,
        Guid resourceId,
        string message,
        List<Alert> createdAlerts,
        CancellationToken cancellationToken)
    {
        var exists = await _context.Alerts.AnyAsync(a =>
            a.CompanyId == companyId &&
            a.Type == type &&
            a.ResourceType == resourceType &&
            a.ResourceId == resourceId &&
            a.ResolvedAt == null,
            cancellationToken);

        if (exists) return;

        var alert = new Alert
        {
            CompanyId = companyId,
            Type = type,
            Severity = severity,
            ResourceType = resourceType,
            ResourceId = resourceId,
            Message = message
        };

        _context.Alerts.Add(alert);
        createdAlerts.Add(alert);
    }

    private record ReplicationEvidence(DateTime SourceObservedAt, Guid? ReplicaStorageConfigId, DateTime? ReplicaVerifiedAt, string? ReplicationError);

    private async Task ResolveRecoveredAlertsAsync(
        Guid companyId,
        AlertType type,
        string resourceType,
        string messagePrefix,
        IEnumerable<Guid> activeResourceIds,
        CancellationToken cancellationToken)
    {
        var activeIds = activeResourceIds.ToHashSet();
        var recoveredAlerts = await _context.Alerts
            .Where(a => a.CompanyId == companyId &&
                        a.Type == type &&
                        a.ResourceType == resourceType &&
                         a.ResolvedAt == null &&
                        a.Message.StartsWith(messagePrefix) &&
                        !activeIds.Contains(a.ResourceId))
            .ToListAsync(cancellationToken);

        foreach (var alert in recoveredAlerts)
        {
            alert.ResolvedAt = DateTime.UtcNow;
            alert.ResolutionReason = "A verificação operacional posterior não identificou mais a condição de alerta.";
            alert.MarkAsUpdated();
        }
    }
}
