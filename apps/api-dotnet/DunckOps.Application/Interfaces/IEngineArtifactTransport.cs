using System.Text.Json;
using System.Text.Json.Serialization;

namespace DunckOps.Application.Interfaces;

public sealed record EngineArtifactSelector(
    Guid CompanyId, string Engine, string Kind, Guid SnapshotId, Guid? CollectionId,
    string? ExpectedManifestSha256, string ExpectedSourceContainerId)
{
    [JsonIgnore]
    public ServerAgentExecutionTarget? Target { get; init; }
}

public sealed record EngineArtifactMetadata(
    string ManifestSha256, JsonElement Manifest, string RelativePath, long SizeBytes, string Format);

public interface IEngineArtifactTransport
{
    Task<EngineArtifactMetadata> InspectAsync(EngineArtifactSelector selector, CancellationToken cancellationToken);
    // Destination ownership remains with caller. Export is a closed native TAR inventory.
    Task ExportAsync(EngineArtifactSelector selector, Stream destination, CancellationToken cancellationToken);
    Task<EngineArtifactMetadata> ImportAsync(EngineArtifactSelector selector, Stream archive, CancellationToken cancellationToken);
    // Caller must hold catalog lease and confirm no dependent collection/restore exists.
    Task DeleteAsync(EngineArtifactSelector selector, CancellationToken cancellationToken);
}
