namespace DunckOps.Application.Interfaces;

public sealed record EngineInitialProtectionRequest(
    Guid CompanyId,
    Guid UserId,
    Guid ProjectId,
    Guid DatabaseId,
    Guid SourceId,
    string Engine,
    string? Version,
    bool Consent);

public sealed record EngineInitialProtectionSchedule(Guid? JobId, string Phase);

public sealed record EngineInitialProtectionView(Guid? JobId, string? Phase, string? Message)
{
    public string? ResultJson { get; init; }
    public bool Completed { get; init; }
    public bool Deferred { get; init; }
    public DateTime? NextAttemptAtUtc { get; init; }
}

// Recurring native restore proof: a new snapshot verified by fingerprint, never touching the log collector.
public sealed record NativeVerificationRun(Guid JobId, string Status, string? Phase, string? Error, DateTime CreatedAt, DateTime? FinishedAt);
public sealed record NativeVerificationView(string Schedule, DateTime? LastVerifiedAtUtc, IReadOnlyList<NativeVerificationRun> Runs)
{
    public string? Cron { get; init; }
    public DateTime? NextAtUtc { get; init; }
    public int? GfsDaily { get; init; }
    public int? GfsWeekly { get; init; }
    public int? GfsMonthly { get; init; }
    public int? GfsHourly { get; init; }
    public int? GfsYearly { get; init; }
    public int? MaxBackupMiB { get; init; }
}

public interface IEngineInitialProtectionJobs
{
    Task<Guid> RequestVerificationAsync(Guid companyId, Guid userId, Guid projectId, Guid databaseId, Guid sourceId, string engine, CancellationToken cancellationToken);
    Task<EngineInitialProtectionView> ExecuteVerificationAsync(Guid jobId, CancellationToken cancellationToken);
    Task<NativeVerificationView> DescribeVerificationsAsync(Guid companyId, Guid databaseId, Guid sourceId, string? schedule, CancellationToken cancellationToken, string? cron = null, DateTime? changedAt = null);
    Task<EngineInitialProtectionSchedule> RestartAsync(EngineInitialProtectionRequest request, CancellationToken cancellationToken);
    Task<EngineInitialProtectionSchedule> ScheduleAsync(EngineInitialProtectionRequest request, CancellationToken cancellationToken);
    Task<EngineInitialProtectionView> DescribeAsync(Guid companyId, Guid databaseId, CancellationToken cancellationToken);
    Task<EngineInitialProtectionView> ExecuteAsync(Guid jobId, CancellationToken cancellationToken);
    Task ReconcileAsync(CancellationToken cancellationToken);
}
