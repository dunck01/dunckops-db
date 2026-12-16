namespace DunckOps.Application.Interfaces;

public sealed record RemotePostgresWalTarget(RemotePostgresTarget Source, Guid ProtectionId, string SourceContainerId, int SourcePort);
public sealed record RemotePostgresWalProof(Guid ProtectionId, Guid ProvisionId, string SourceContainerId,
    string State, string RuntimeContainerId, string VolumeName, string SystemIdentifier, int Timeline,
    long WalSegmentBytes, string[] CompletedSegments, bool DispatchFenced = false);
public sealed record RemotePostgresWalRange(string StartLsn, string EndLsn, int Timeline);

public interface IRemotePostgresWalRunner
{
    Task<RemotePostgresWalProof?> ExecuteAsync(RemotePostgresWalTarget target, bool inspectOnly, CancellationToken ct);
    Task<RemotePostgresWalProof?> StopAsync(RemotePostgresWalTarget target, CancellationToken ct);
    Task<RemotePostgresWalProof?> FenceUnstartedAsync(RemotePostgresWalTarget target, CancellationToken ct);
    Task<RemotePostgresWalRange?> ReadWalRangeAsync(RemotePostgresWalTarget target, Guid backupId, CancellationToken ct);
    // First base publication starts one read-only native verification helper. Never invoke from
    // reconciliation; never return a stream outside the authenticated tunnel callback.
    Task ReadArchiveAsync(RemotePostgresWalTarget target, Guid archiveId, Guid? backupId, string nativeName, string bindingSha256,
        Func<Stream, CancellationToken, Task> consume, CancellationToken ct);
}

public interface IRemotePostgresProtectionReconciler
{
    Task InspectAsync(Guid companyId, Guid protectionId, CancellationToken ct);
    Task StopAsync(Guid companyId, Guid protectionId, CancellationToken ct);
    Task FenceUnstartedAsync(Guid companyId, Guid protectionId, CancellationToken ct);
}
