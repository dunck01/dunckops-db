using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.ControlPlane;

public record GetDashboardQuery(Guid CompanyId, Guid UserId) : IRequest<DashboardDto>;

public record DashboardDto(
    DashboardSummaryDto Summary,
    List<DashboardDatabaseDto> Databases,
    List<DashboardAlertDto> CriticalAlerts,
    List<DashboardChartPointDto> StorageHistory,
    List<DashboardChartPointDto> BackupHistory,
    List<DashboardChartPointDto> ConnectionHistory,
    List<DashboardJobMetricDto> JobMetrics,
    List<DashboardFailureChartPointDto> FailureBreakdown
);

public record DashboardSummaryDto(int DatabaseCount, int CriticalDatabaseCount, int WarningDatabaseCount, int PendingAlertCount);
public record DashboardDatabaseDto(Guid Id, string Name, string Risk, object Project, object? LatestMetric, object? LatestBackup, object? RpoStats, object? PitrHealth, string? Engine = null);
public record DashboardAlertDto(Guid Id, string Type, string Message, DateTime CreatedAt);
public record DashboardChartPointDto(string Time, decimal Value);
public record DashboardJobMetricDto(string Type, int CompletedCount, int FailedCount, int RunningCount, decimal AverageDurationSeconds, decimal? LastDurationSeconds);
public record DashboardFailureChartPointDto(string Type, int Count);

public class GetDashboardQueryHandler : IRequestHandler<GetDashboardQuery, DashboardDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IEnginePitrReader _enginePitr;
    // Each native read starts a collection-status runtime on the agent; the dashboard polls every 30 s, so reuse a fresh read.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid, Guid), (DateTime At, EnginePitrEvidence Evidence)> NativeEvidence = new();

    public GetDashboardQueryHandler(IApplicationDbContext context, IAuthorizationService authorizationService, IEnginePitrReader enginePitr)
    {
        _context = context;
        _authorizationService = authorizationService;
        _enginePitr = enginePitr;
    }

    public async Task<DashboardDto> Handle(GetDashboardQuery request, CancellationToken cancellationToken)
    {
        var accessibleDatabaseIds = await _authorizationService.GetAccessibleDatabaseIdsForPermissionAsync(request.CompanyId, request.UserId, "view", cancellationToken);
        if (accessibleDatabaseIds != null && accessibleDatabaseIds.Count == 0)
        {
            return new DashboardDto(
                new DashboardSummaryDto(0, 0, 0, 0),
                new List<DashboardDatabaseDto>(),
                new List<DashboardAlertDto>(),
                new List<DashboardChartPointDto>(),
                new List<DashboardChartPointDto>(),
                new List<DashboardChartPointDto>(),
                new List<DashboardJobMetricDto>(),
                new List<DashboardFailureChartPointDto>()
            );
        }

        var dbsQuery = _context.DatabaseInstances.AsNoTracking()
            .Include(d => d.Project)
            // A delayed standby is a recovery copy of its primary, not a database with its own protection to rate.
            .Where(d => d.CompanyId == request.CompanyId && !d.IsTemporary && d.BranchRole != Domain.Enums.DatabaseBranchRole.DelayedStandby);

        if (accessibleDatabaseIds != null)
        {
            dbsQuery = dbsQuery.Where(d => accessibleDatabaseIds.Contains(d.Id));
        }

        var dbs = await dbsQuery.ToListAsync(cancellationToken);
        var dbIds = dbs.Select(d => d.Id).ToList();

        var backupIds = await _context.Backups.AsNoTracking()
            .Where(backup => backup.CompanyId == request.CompanyId && dbIds.Contains(backup.DatabaseInstanceId))
            .Select(backup => backup.Id)
            .ToListAsync(cancellationToken);
        var restoreIds = await _context.RestoreJobs.AsNoTracking()
            .Where(restore => restore.CompanyId == request.CompanyId && dbIds.Contains(restore.SourceDatabaseId))
            .Select(restore => restore.Id)
            .ToListAsync(cancellationToken);
        var alerts = await _context.Alerts.AsNoTracking()
            .Where(a => a.CompanyId == request.CompanyId && a.ResolvedAt == null && a.AcknowledgedAt == null &&
                        ((a.ResourceType == "database" && dbIds.Contains(a.ResourceId)) ||
                         (a.ResourceType == "backup" && backupIds.Contains(a.ResourceId)) ||
                         (a.ResourceType == "restore" && restoreIds.Contains(a.ResourceId))))
            .OrderByDescending(a => a.CreatedAt)
            .ToListAsync(cancellationToken);

        var past24Hours = DateTime.UtcNow.AddHours(-24);

        var recentBackups = await _context.Backups.AsNoTracking()
            .Where(b => b.CompanyId == request.CompanyId &&
                dbIds.Contains(b.DatabaseInstanceId) &&
                b.Status == Domain.Enums.JobStatus.Completed &&
                b.Type == Domain.Enums.BackupType.Full &&
                b.IntegrityError == null &&
                (b.DatabaseInstance.Engine != Domain.Enums.DatabaseEngine.Postgresql ||
                 (b.ManifestSha256 != null &&
                  b.ArtifactCount > 0 &&
                  b.Artifacts.Count(a =>
                      a.StorageConfigId == b.StorageConfigId &&
                      a.Sha256 != null &&
                      a.Sha256 != string.Empty) == b.ArtifactCount)))
            .OrderByDescending(b => b.CompletedAt)
            .ToListAsync(cancellationToken);

        var recentWals = await _context.Backups.AsNoTracking()
            .Where(b => b.CompanyId == request.CompanyId && dbIds.Contains(b.DatabaseInstanceId) && b.Status == Domain.Enums.JobStatus.Completed && b.Type == Domain.Enums.BackupType.Wal)
            .OrderByDescending(b => b.CompletedAt)
            .ToListAsync(cancellationToken);

        var recentMetrics = await _context.MetricSnapshots.AsNoTracking()
            .Where(m => m.CompanyId == request.CompanyId && dbIds.Contains(m.DatabaseInstanceId) && m.CollectedAt >= past24Hours)
            .OrderByDescending(m => m.CollectedAt)
            .ToListAsync(cancellationToken);

        var recentRestoreJobs = await _context.RestoreJobs.AsNoTracking()
            .Where(r => r.CompanyId == request.CompanyId && dbIds.Contains(r.SourceDatabaseId) && r.CreatedAt >= past24Hours)
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync(cancellationToken);

        var pitrPolicies = await _context.BackupPolicys.AsNoTracking()
            .Where(p => p.CompanyId == request.CompanyId && dbIds.Contains(p.DatabaseInstanceId ?? Guid.Empty) && p.PitrEnabled)
            .ToListAsync(cancellationToken);
        var pitrGapDatabaseIds = await _context.PitrGaps.AsNoTracking()
            .Where(g => g.CompanyId == request.CompanyId && dbIds.Contains(g.DatabaseInstanceId))
            .Select(g => g.DatabaseInstanceId)
            .Distinct()
            .ToListAsync(cancellationToken);
        var confirmedWalArtifacts = await _context.WalArchiveArtifacts.AsNoTracking()
            .Where(a => a.CompanyId == request.CompanyId &&
                        dbIds.Contains(a.DatabaseInstanceId) &&
                        a.ChecksumVerifiedAt != null &&
                        !string.IsNullOrWhiteSpace(a.Sha256))
            .GroupBy(a => a.DatabaseInstanceId)
            .Select(g => new
            {
                DatabaseId = g.Key,
                Count = g.Count(),
                LastChecksumVerifiedAt = g.Max(a => a.ChecksumVerifiedAt)
            })
            .ToListAsync(cancellationToken);

        var criticalDbCount = 0;
        var warningDbCount = 0;

        var mappedDbs = new List<DashboardDatabaseDto>();

        foreach (var db in dbs)
        {
            var latestBackup = recentBackups.FirstOrDefault(b => b.DatabaseInstanceId == db.Id);
            var latestWal = recentWals.FirstOrDefault(b => b.DatabaseInstanceId == db.Id);
            var latestMetric = recentMetrics.FirstOrDefault(m => m.DatabaseInstanceId == db.Id);
            var pitrPolicy = pitrPolicies.FirstOrDefault(p => p.DatabaseInstanceId == db.Id);
            var walEvidence = confirmedWalArtifacts.FirstOrDefault(a => a.DatabaseId == db.Id);
            var isPostgres = db.Engine == Domain.Enums.DatabaseEngine.Postgresql;
            // Native engines are protected by verified snapshots and log collection, not by Backups rows or a backup policy.
            if (db.Engine is Domain.Enums.DatabaseEngine.Mysql or Domain.Enums.DatabaseEngine.Mariadb or Domain.Enums.DatabaseEngine.Mongodb or Domain.Enums.DatabaseEngine.Cassandra)
            {
                var key = (request.CompanyId, db.Id);
                EnginePitrEvidence evidence;
                if (NativeEvidence.TryGetValue(key, out var cached) && DateTime.UtcNow - cached.At < TimeSpan.FromSeconds(60)) evidence = cached.Evidence;
                else NativeEvidence[key] = (DateTime.UtcNow, evidence = await _enginePitr.ReadAsync(request.CompanyId, db.Id, cancellationToken));
                var chainFailed = evidence.ChainState == "failed";
                var nativeState = !evidence.SnapshotId.HasValue ? "Unknown"
                    : chainFailed ? "Compromised"
                    : !evidence.CollectionId.HasValue || evidence.ChainState == "stopped" ? "Disabled"
                    : evidence.CoverageEndUtc.HasValue ? "Healthy" : "Unknown";
                // A live binlog/oplog chain without coverage means no writes yet: the collector seals new events within minutes.
                // Cassandra only covers after two full commitlog segments, so unsealed writes there are real exposure.
                var nativeRisk = !evidence.SnapshotId.HasValue || chainFailed ? "critical"
                    : evidence.ChainState == "collecting" && (evidence.CoverageEndUtc.HasValue || db.Engine != Domain.Enums.DatabaseEngine.Cassandra)
                        ? "healthy" : "warning";
                if (nativeRisk == "critical") criticalDbCount++;
                else if (nativeRisk == "warning") warningDbCount++;
                var nativeLastLog = evidence.CoverageEndUtc;
                mappedDbs.Add(new DashboardDatabaseDto(
                    db.Id, db.Name, nativeRisk,
                    new { db.Project?.Name },
                    latestMetric != null ? new { collectedAt = latestMetric.CollectedAt, databaseSizeBytes = latestMetric.DatabaseSizeBytes } : null,
                    evidence.SnapshotCompletedAtUtc.HasValue ? new { createdAt = evidence.SnapshotCompletedAtUtc, durationMs = (int?)null } : null,
                    new
                    {
                        rpoMinutes = nativeLastLog.HasValue ? Math.Max(0, (int)(DateTime.UtcNow - nativeLastLog.Value).TotalMinutes) : -1,
                        lastWalTime = nativeLastLog,
                        targetSeconds = (int?)null
                    },
                    new { state = nativeState, confirmedWalCount = evidence.SealedSegmentCount, lastChecksumVerifiedAt = (DateTime?)null },
                    db.Engine.ToString().ToLowerInvariant()));
                continue;
            }
            var effectiveWalCount = walEvidence?.Count ?? (!isPostgres && latestBackup != null ? 2 : 0);
            var effectiveLastChecksumAt = walEvidence?.LastChecksumVerifiedAt ?? (!isPostgres ? (latestWal?.CompletedAt ?? latestBackup?.CompletedAt) : null);
            var hasPhysicalGap = isPostgres && pitrGapDatabaseIds.Contains(db.Id);
            var metricStale = latestMetric == null || latestMetric.CollectedAt < DateTime.UtcNow.AddMinutes(-15);
            var lastIntegrityCheck = latestBackup?.IntegrityCheckedAt ?? latestBackup?.IntegrityVerifiedAt ?? latestBackup?.VerifiedAt ?? latestBackup?.CompletedAt;
            var backupIntegrityStale = lastIntegrityCheck < DateTime.UtcNow.AddHours(-24);

            var risk = "healthy";
            var hoursSinceBackup = latestBackup?.CompletedAt.HasValue == true 
                ? (DateTime.UtcNow - latestBackup.CompletedAt.Value).TotalHours 
                : int.MaxValue;

            var rpoBaseDate = latestMetric?.LastArchivedAt ?? latestWal?.CompletedAt ?? latestBackup?.CompletedAt;
            var rpoMinutes = rpoBaseDate.HasValue 
                ? (int)(DateTime.UtcNow - rpoBaseDate.Value).TotalMinutes 
                : -1;

            var rpoTargetMinutes = pitrPolicy == null ? (int?)null : Math.Max(1, (int)Math.Ceiling(pitrPolicy.WalIntervalSeconds / 60d));
            // LastArchivedAt is sampled every 5 min (database-metrics-collector): allow one sampling interval before warning.
            var rpoExceedsTarget = isPostgres && rpoTargetMinutes.HasValue && rpoMinutes >= 0 && rpoMinutes > rpoTargetMinutes.Value + 5;
            if (hasPhysicalGap || latestBackup == null || (isPostgres && !metricStale && rpoTargetMinutes.HasValue && rpoMinutes > rpoTargetMinutes.Value * 12))
            {
                risk = "critical";
                criticalDbCount++;
            }
            else if (backupIntegrityStale || rpoExceedsTarget || (pitrPolicy != null && (effectiveWalCount < 2 || (isPostgres && metricStale))))
            {
                risk = "warning";
                warningDbCount++;
            }

            var metricObj = latestMetric != null 
                ? new { collectedAt = latestMetric.CollectedAt, databaseSizeBytes = latestMetric.DatabaseSizeBytes } 
                : null;
            
            var backupObj = latestBackup != null 
                ? new { createdAt = latestBackup.CompletedAt, durationMs = latestBackup.DurationMs } 
                : null;

            var rpoObj = new { 
                rpoMinutes = rpoMinutes, 
                lastWalTime = latestMetric?.LastArchivedAt ?? latestWal?.CompletedAt ?? (!isPostgres ? latestBackup?.CompletedAt : null),
                targetSeconds = pitrPolicy?.WalIntervalSeconds
            };

            var latestValidation = recentRestoreJobs.FirstOrDefault(restore =>
                restore.SourceDatabaseId == db.Id && restore.IsValidation &&
                (restore.Status == Domain.Enums.JobStatus.Completed || restore.Status == Domain.Enums.JobStatus.Failed || restore.Status == Domain.Enums.JobStatus.DeadLetter));
            var pitrHealth = new
            {
                state = pitrPolicy == null
                    ? "Disabled"
                    : hasPhysicalGap
                        ? "Compromised"
                        : effectiveWalCount < 2 || (isPostgres && metricStale)
                            ? "Unknown"
                            : latestBackup == null || backupIntegrityStale || (isPostgres && latestValidation?.Status != Domain.Enums.JobStatus.Completed) || rpoExceedsTarget
                                ? "Degraded"
                                : "Healthy",
                confirmedWalCount = effectiveWalCount,
                lastChecksumVerifiedAt = effectiveLastChecksumAt
            };

            mappedDbs.Add(new DashboardDatabaseDto(
                db.Id, db.Name, risk, 
                new { db.Project?.Name }, 
                metricObj, 
                backupObj,
                rpoObj,
                pitrHealth,
                db.Engine.ToString().ToLowerInvariant()
            ));
        }

        var criticalAlerts = alerts.Where(a => a.Severity == Domain.Enums.AlertSeverity.Critical)
            .Take(10)
            .Select(a => new DashboardAlertDto(a.Id, a.Type.ToString(), a.Message, a.CreatedAt)).ToList();

        // Agrupamento histórico (últimas 24 horas)
        var now = DateTime.UtcNow;
        var startOfHour = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0, DateTimeKind.Utc);
        
        var storageHistory = new List<DashboardChartPointDto>();
        var connectionHistory = new List<DashboardChartPointDto>();
        var backupHistory = new List<DashboardChartPointDto>();

        for (int i = 23; i >= 0; i--)
        {
            var currentHour = startOfHour.AddHours(-i);
            var nextHour = currentHour.AddHours(1);
            var hourLabel = currentHour.ToString("HH:mm");

            // Backups concluidos nesta hora
            var backupsInHour = recentBackups.Count(b => b.CompletedAt >= currentHour && b.CompletedAt < nextHour);
            backupHistory.Add(new DashboardChartPointDto(hourLabel, backupsInHour));

            // Para storage e conexoes, pegamos a métrica mais recente que ocorreu até nextHour para cada banco
            long totalStorage = 0;
            int totalConns = 0;

            foreach (var dbId in dbIds)
            {
                var metricForDb = recentMetrics
                    .Where(m => m.DatabaseInstanceId == dbId && m.CollectedAt < nextHour)
                    .OrderByDescending(m => m.CollectedAt)
                    .FirstOrDefault();

                if (metricForDb != null)
                {
                    totalStorage += metricForDb.DatabaseSizeBytes;
                    totalConns += metricForDb.Connections;
                }
            }

            // Converter bytes para GB para facilitar leitura no grafico
            decimal storageGb = Math.Round(totalStorage / (1024m * 1024m * 1024m), 2);

            storageHistory.Add(new DashboardChartPointDto(hourLabel, storageGb));
            connectionHistory.Add(new DashboardChartPointDto(hourLabel, totalConns));
        }

        var recentBackupJobs = await _context.Backups.AsNoTracking()
            .Where(b => b.CompanyId == request.CompanyId && dbIds.Contains(b.DatabaseInstanceId) && b.CreatedAt >= past24Hours)
            .OrderByDescending(b => b.CreatedAt)
            .ToListAsync(cancellationToken);

        var jobMetrics = new List<DashboardJobMetricDto>
        {
            BuildJobMetric("backup", recentBackupJobs.Select(b => new JobMetricSource(b.Status, b.DurationMs, b.CreatedAt, b.CompletedAt))),
            BuildJobMetric("restore", recentRestoreJobs.Where(r => !r.IsValidation).Select(r => new JobMetricSource(r.Status, r.DurationMs, r.CreatedAt, r.CompletedAt))),
            BuildJobMetric("validation", recentRestoreJobs.Where(r => r.IsValidation).Select(r => new JobMetricSource(r.Status, r.DurationMs, r.CreatedAt, r.CompletedAt)))
        };

        var failureBreakdown = recentBackupJobs
            .Where(b => b.Status == Domain.Enums.JobStatus.Failed || b.Status == Domain.Enums.JobStatus.DeadLetter)
            .Select(b => CategorizeFailure(b.ErrorMessage ?? b.Logs))
            .Concat(recentRestoreJobs
                .Where(r => r.Status == Domain.Enums.JobStatus.Failed || r.Status == Domain.Enums.JobStatus.DeadLetter)
                .Select(r => CategorizeFailure(r.ErrorMessage ?? r.Logs)))
            .GroupBy(category => category)
            .Select(group => new DashboardFailureChartPointDto(group.Key, group.Count()))
            .OrderByDescending(item => item.Count)
            .ThenBy(item => item.Type)
            .ToList();

        return new DashboardDto(
            new DashboardSummaryDto(dbs.Count, criticalDbCount, warningDbCount, alerts.Count),
            mappedDbs.OrderBy(d => d.Risk == "critical" ? 0 : d.Risk == "warning" ? 1 : 2).ToList(),
            criticalAlerts,
            storageHistory,
            backupHistory,
            connectionHistory,
            jobMetrics,
            failureBreakdown
        );
    }

    private static DashboardJobMetricDto BuildJobMetric(string type, IEnumerable<JobMetricSource> jobs)
    {
        var list = jobs.ToList();
        var completedDurations = list
            .Where(j => j.Status == Domain.Enums.JobStatus.Completed && j.DurationMs.HasValue)
            .Select(j => j.DurationMs!.Value)
            .ToList();
        var lastDurationMs = list
            .Where(j => j.DurationMs.HasValue)
            .OrderByDescending(j => j.CompletedAt ?? j.CreatedAt)
            .Select(j => j.DurationMs)
            .FirstOrDefault();

        return new DashboardJobMetricDto(
            type,
            list.Count(j => j.Status == Domain.Enums.JobStatus.Completed),
            list.Count(j => j.Status == Domain.Enums.JobStatus.Failed),
            list.Count(j => j.Status == Domain.Enums.JobStatus.Pending || j.Status == Domain.Enums.JobStatus.Running),
            completedDurations.Count == 0 ? 0 : Math.Round((decimal)completedDurations.Average() / 1000m, 1),
            lastDurationMs.HasValue ? Math.Round(lastDurationMs.Value / 1000m, 1) : null
        );
    }

    private static string CategorizeFailure(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return "Desconhecida";

        var text = message.ToLowerInvariant();
        if (text.Contains("credential") || text.Contains("password") || text.Contains("authentication") || text.Contains("permission denied")) return "Credencial Incorreta";
        if (text.Contains("wal") || text.Contains("archive") || text.Contains("timeline")) return "Erro no WAL";
        if (text.Contains("docker") || text.Contains("container")) return "Erro no Docker";
        if (text.Contains("ssh") || text.Contains("host key")) return "Timeout/Erro de SSH";
        if (text.Contains("storage") || text.Contains("s3") || text.Contains("bucket") || text.Contains("r2")) return "Falha de Storage";
        if (text.Contains("timeout") || text.Contains("timed out") || text.Contains("canceled") || text.Contains("cancelled")) return "Timeout";
        if (text.Contains("connection") || text.Contains("network") || text.Contains("refused")) return "Erro de Rede";

        return "Erro Operacional";
    }

    private sealed record JobMetricSource(Domain.Enums.JobStatus Status, int? DurationMs, DateTime CreatedAt, DateTime? CompletedAt);
}
