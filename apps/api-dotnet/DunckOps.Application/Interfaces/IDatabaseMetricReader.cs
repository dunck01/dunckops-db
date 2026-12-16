using DunckOps.Domain.Entities;

namespace DunckOps.Application.Interfaces;

public record DatabaseRuntimeMetrics(
    int Connections,
    long DatabaseSizeBytes,
    double CacheHitRatio,
    int Deadlocks,
    int LongRunningTxCount,
    int IdleInTxCount,
    long TempFilesBytes,
    int ArchivedWalCount,
    int FailedWalCount,
    DateTime? LastArchivedAt,
    // PostgreSQL primary only: the segment being written directly follows the last archived one (RPO bounded by archive_timeout).
    bool WalArchiveCaughtUp = false);

public record QueryPerformanceMetrics(
    string QueryHash,
    string QueryText,
    long Calls,
    double TotalTimeMs,
    double MeanTimeMs,
    double MaxTimeMs,
    double MinTimeMs,
    long Rows,
    long SharedBlksHit,
    long SharedBlksRead,
    double StddevTimeMs);

public interface IDatabaseMetricReader
{
    Task<DatabaseRuntimeMetrics?> CollectPostgreSqlAsync(DatabaseInstance database, CancellationToken cancellationToken);
    Task<List<QueryPerformanceMetrics>> CollectQueryPerformanceAsync(DatabaseInstance database, CancellationToken cancellationToken);
}
