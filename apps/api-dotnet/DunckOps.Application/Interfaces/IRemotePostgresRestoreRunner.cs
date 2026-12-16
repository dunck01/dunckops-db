namespace DunckOps.Application.Interfaces;

public sealed record RemotePostgresRestoreTarget(
    RemotePostgresTarget Source,
    Guid RestoreId,
    Guid BackupId,
    string TargetName,
    string NewTargetPassword,
    string ExpectedManifestSha256,
    int? ExpectedFixtureCount = null,
    string? ExpectedFixtureChecksumMd5 = null)
{
    public override string ToString() => nameof(RemotePostgresRestoreTarget);
}

public sealed record RemotePostgresRestoreProof(
    Guid RestoreId,
    Guid ProvisionId,
    Guid BackupId,
    string TargetName,
    string State,
    string TargetContainerId,
    int? TargetPort,
    string TargetVolumeName,
    string? VerifiedManifestSha256,
    long? RestoredBytes,
    int? RestoredFileCount,
    string? ComparisonProof);

public interface IRemotePostgresRestoreRunner
{
    Task<RemotePostgresRestoreProof?> ExecuteAsync(RemotePostgresRestoreTarget target, bool inspectOnly, CancellationToken ct);
}
