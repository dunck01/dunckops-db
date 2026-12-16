using DunckOps.Application.Interfaces;
using DunckOps.Application.Common.Observability;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DunckOps.Application.Jobs;

public class DatabaseMetricsCollectorJob
{
    private readonly IApplicationDbContext _context;
    private readonly IDatabaseMetricReader _databaseMetricReader;
    private readonly IStorageUsageCalculator _storageUsageCalculator;
    private readonly IMonitoringPublisher _monitoringPublisher;
    private readonly ILogger<DatabaseMetricsCollectorJob> _logger;
    private readonly DunckOpsMetrics _metrics;

    public DatabaseMetricsCollectorJob(
        IApplicationDbContext context,
        IDatabaseMetricReader databaseMetricReader,
        IStorageUsageCalculator storageUsageCalculator,
        IMonitoringPublisher monitoringPublisher,
        ILogger<DatabaseMetricsCollectorJob> logger,
        DunckOpsMetrics metrics)
    {
        _context = context;
        _databaseMetricReader = databaseMetricReader;
        _storageUsageCalculator = storageUsageCalculator;
        _monitoringPublisher = monitoringPublisher;
        _logger = logger;
        _metrics = metrics;
    }

    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var databases = await _context.DatabaseInstances
                .AsNoTracking()
                .Where(d => !d.IsTemporary && d.Provider != DatabaseProvider.RemoteAgent)
                .Include(d => d.ConnectionSecret)
                .Include(d => d.StorageConfig)
                    .ThenInclude(s => s!.AccessKeySecret)
                .Include(d => d.StorageConfig)
                    .ThenInclude(s => s!.SecretKeySecret)
                .ToListAsync(cancellationToken);

            var now = DateTime.UtcNow;
            var snapshots = new List<MetricSnapshot>(databases.Count);
            var databaseIds = databases.Select(database => database.Id).ToList();
            var walEvidence = await _context.WalArchiveArtifacts
                .AsNoTracking()
                .Where(artifact => databaseIds.Contains(artifact.DatabaseInstanceId))
                .GroupBy(artifact => artifact.DatabaseInstanceId)
                .Select(group => new
                {
                    DatabaseId = group.Key,
                    ArchivedWalCount = group.Count(),
                    LastArchivedAt = group.Max(artifact => artifact.ObjectLastModifiedAt)
                })
                .ToDictionaryAsync(evidence => evidence.DatabaseId, cancellationToken);

            var walBytes = await _context.WalArchiveArtifacts
                .AsNoTracking()
                .Where(artifact => databaseIds.Contains(artifact.DatabaseInstanceId))
                .GroupBy(artifact => artifact.DatabaseInstanceId)
                .Select(group => new { DatabaseId = group.Key, Bytes = group.Sum(artifact => artifact.SizeBytes) })
                .ToDictionaryAsync(item => item.DatabaseId, item => item.Bytes, cancellationToken);
            var backupBytes = await _context.BackupArtifacts
                .AsNoTracking()
                .Where(artifact => databaseIds.Contains(artifact.Backup.DatabaseInstanceId))
                .GroupBy(artifact => artifact.Backup.DatabaseInstanceId)
                .Select(group => new { DatabaseId = group.Key, Bytes = group.Sum(artifact => artifact.SizeBytes) })
                .ToDictionaryAsync(item => item.DatabaseId, item => item.Bytes, cancellationToken);
            var artifactBytes = databaseIds.ToDictionary(
                id => id,
                id => (walBytes.TryGetValue(id, out var wal) ? wal : 0) + (backupBytes.TryGetValue(id, out var full) ? full : 0));

        foreach (var database in databases)
        {
            var runtimeMetrics = await CollectRuntimeMetricsAsync(database, cancellationToken);

            var archivedWalBytes = await CollectStorageBytesAsync(database, artifactBytes, cancellationToken);
            var hasWalEvidence = walEvidence.TryGetValue(database.Id, out var evidence);

            snapshots.Add(new MetricSnapshot
            {
                CompanyId = database.CompanyId,
                DatabaseInstanceId = database.Id,
                Connections = runtimeMetrics?.Connections ?? 0,
                DatabaseSizeBytes = runtimeMetrics?.DatabaseSizeBytes ?? 0,
                CacheHitRatio = runtimeMetrics?.CacheHitRatio ?? 0,
                Deadlocks = runtimeMetrics?.Deadlocks ?? 0,
                LongRunningTxCount = runtimeMetrics?.LongRunningTxCount ?? 0,
                IdleInTxCount = runtimeMetrics?.IdleInTxCount ?? 0,
                TempFilesBytes = runtimeMetrics?.TempFilesBytes ?? 0,
                ArchivedWalCount = hasWalEvidence ? evidence!.ArchivedWalCount : runtimeMetrics?.ArchivedWalCount ?? 0,
                ArchivedWalBytes = archivedWalBytes,
                FailedWalCount = runtimeMetrics?.FailedWalCount ?? 0,
                // Archive confirmed current at collection time when the primary has written nothing since the last archived segment,
                // but only if storage already holds that segment: archive_command can return 0 without writing to the bucket.
                LastArchivedAt = runtimeMetrics?.WalArchiveCaughtUp == true && hasWalEvidence && runtimeMetrics.LastArchivedAt is { } archivedAt &&
                    evidence!.LastArchivedAt >= archivedAt.AddMinutes(-10)
                    ? now : hasWalEvidence ? evidence!.LastArchivedAt : runtimeMetrics?.LastArchivedAt,
                CollectedAt = now
            });
        }

        _context.MetricSnapshots.AddRange(snapshots);
        await _context.SaveChangesAsync(cancellationToken);

        // Enviar via SignalR
        foreach (var snapshot in snapshots)
        {
            const bool advancedEnabled = true;
            var dto = new DunckOps.Application.Queries.Metrics.MetricSnapshotDto(
                snapshot.Id,
                snapshot.Connections,
                snapshot.DatabaseSizeBytes,
                snapshot.ArchivedWalCount,
                snapshot.ArchivedWalBytes,
                snapshot.FailedWalCount,
                snapshot.LastArchivedAt,
                snapshot.CollectedAt,
                advancedEnabled ? snapshot.CacheHitRatio : null,
                advancedEnabled ? snapshot.Deadlocks : null,
                advancedEnabled ? snapshot.LongRunningTxCount : null,
                advancedEnabled ? snapshot.IdleInTxCount : null,
                advancedEnabled ? snapshot.TempFilesBytes : null
            );

            await _monitoringPublisher.PublishMetricSnapshotAsync(snapshot.CompanyId, snapshot.DatabaseInstanceId, dto);
        }

        _logger.LogInformation("Database metrics collection completed and published for {DatabaseCount} databases.", databases.Count);
        }
        finally
        {
            stopwatch.Stop();
            _metrics.MetricCollectionDurationSeconds.Record(stopwatch.Elapsed.TotalSeconds);
        }
    }

    private async Task<DatabaseRuntimeMetrics?> CollectRuntimeMetricsAsync(DatabaseInstance database, CancellationToken cancellationToken)
    {
        try
        {
            return await _databaseMetricReader.CollectPostgreSqlAsync(database, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to collect {Engine} metrics for database {DatabaseId}.", database.Engine, database.Id);
            return null;
        }
    }

    private async Task<long> CollectStorageBytesAsync(
        DatabaseInstance database,
        IReadOnlyDictionary<Guid, long> artifactBytes,
        CancellationToken cancellationToken)
    {
        if (artifactBytes.TryGetValue(database.Id, out var catalogBytes) && catalogBytes > 0)
        {
            return catalogBytes;
        }

        try
        {
            return await _storageUsageCalculator.GetArchivedStorageBytesAsync(database, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to collect archived storage bytes for database {DatabaseId}.", database.Id);
            return 0;
        }
    }
}
