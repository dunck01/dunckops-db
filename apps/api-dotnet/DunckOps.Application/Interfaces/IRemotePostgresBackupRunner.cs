namespace DunckOps.Application.Interfaces;

public sealed record RemotePostgresBackupTarget(RemotePostgresTarget Source, Guid BackupId, string SourceContainerId, int SourcePort)
{
    public override string ToString() => nameof(RemotePostgresBackupTarget);
}
public sealed record RemotePostgresBackupProof(Guid BackupId, Guid ProvisionId, string SourceContainerId,
    string State, string RuntimeContainerId, string VolumeName, string? ManifestSha256, long? SizeBytes, int? FileCount,
    bool DispatchFenced = false);

public interface IRemotePostgresBackupRunner
{
    Task<RemotePostgresBackupProof?> ExecuteAsync(RemotePostgresBackupTarget target, bool inspectOnly, CancellationToken ct);
    Task<RemotePostgresBackupProof?> FenceUnstartedAsync(RemotePostgresBackupTarget target, CancellationToken ct);
}
