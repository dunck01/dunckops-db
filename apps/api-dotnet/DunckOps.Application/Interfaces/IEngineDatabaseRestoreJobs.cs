namespace DunckOps.Application.Interfaces;

// Restore of an engine-managed database into a NEW managed database (never over the source).
// SnapshotId alone restores the snapshot; with CollectionId + TargetTimeUtc it is a point-in-time restore.
public sealed record EngineDatabaseRestoreRequest(
    Guid CompanyId, Guid UserId, Guid ProjectId, Guid SourceDatabaseId, string Engine, string Name,
    string Username, string Password, Guid SnapshotId, Guid? CollectionId, string? TargetTimeUtc, bool ProtectionConsent);

public sealed record EngineDatabaseRestoreSchedule(Guid JobId, string Phase);

public sealed record EngineDatabaseRestoreOutcome(bool Completed, string Phase, string? ErrorCode, string ResultJson);

public interface IEngineDatabaseRestoreJobs
{
    Task<EngineDatabaseRestoreSchedule> ScheduleAsync(EngineDatabaseRestoreRequest request, CancellationToken cancellationToken);
    Task<EngineDatabaseRestoreOutcome> ExecuteAsync(Guid jobId, CancellationToken cancellationToken);
}
