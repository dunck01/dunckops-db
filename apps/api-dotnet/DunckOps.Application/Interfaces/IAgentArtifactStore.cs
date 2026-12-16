namespace DunckOps.Application.Interfaces;

public sealed record AgentArtifactStatus(bool Ready, string? Sha256, long? Bytes);
public interface IAgentArtifactStore
{
    Task<AgentArtifactStatus> StatusAsync(CancellationToken ct);
    Task<AgentArtifactStatus> UploadAsync(Stream stream, CancellationToken ct);
    Task<Stream> OpenApprovedAsync(ApprovedAgentRelease release, CancellationToken ct);
}
