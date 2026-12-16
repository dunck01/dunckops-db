namespace DunckOps.Application.Interfaces;

// Native engine provisioning on a server with a dedicated agent, through the agent tunnel (never the global agent).
public interface IRemoteEngineProvisioner
{
    Task<DockerEngineContainerResult> CreateAsync(ServerAgentExecutionTarget target, DockerEngineContainerRequest request, CancellationToken ct);
    Task CleanupAsync(ServerAgentExecutionTarget target, DockerEngineContainerResult result, Guid companyId, CancellationToken ct);
    // Deleting a remote database with "remove from Docker": stop and remove the container and its volumes on that server.
    Task RemoveAsync(ServerAgentExecutionTarget target, string containerName, CancellationToken ct);
}
