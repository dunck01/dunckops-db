using System.Text.Json.Serialization;

namespace DunckOps.Application.Interfaces;

// Construct only from authorized, leased database catalog rows, never HTTP/job payloads.
public sealed record EngineArtifactReplicaReference(
    Guid CompanyId, Guid ProjectId, Guid StorageConfigId, string Engine,
    Guid SourceId, Guid SnapshotId, Guid ReplicaId, string ManifestSha256,
    [property: JsonIgnore] string EncryptedDataKey);

public sealed record EngineArtifactBundleReceipt(
    string ObjectKey, string PlainSha256, string CipherSha256,
    long PlainSizeBytes, long CipherSizeBytes, string? ObjectVersionId)
{
    [JsonIgnore] public bool ArchiveConsumed { get; init; } = true;
}

public interface IEngineArtifactStore
{
    // Persist wrapped key and immutable replica ID before calling PublishAsync.
    string CreateEncryptedDataKey();
    Task<EngineArtifactBundleReceipt> PublishAsync(EngineArtifactReplicaReference replica,
        Stream nativeArchive, CancellationToken cancellationToken);
    // Verify authenticated terminal frame and receipt before consumer finalizes import.
    Task RecoverAsync(EngineArtifactReplicaReference replica, EngineArtifactBundleReceipt receipt,
        Stream destination, CancellationToken cancellationToken);
    Task DeleteAsync(EngineArtifactReplicaReference replica, EngineArtifactBundleReceipt receipt,
        CancellationToken cancellationToken);
}
