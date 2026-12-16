namespace DunckOps.Application.Interfaces;

public sealed record ServerAgentExecutionTarget(
    Guid CompanyId,
    Guid ServerId,
    Guid BindingId,
    Guid AgentInstanceId,
    long? ExpectedBindingRevision = null);

public interface IServerAgentTunnelClient
{
    Task<T> ExecuteAsync<T>(
        ServerAgentExecutionTarget target,
        TimeSpan timeout,
        Func<HttpClient, CancellationToken, Task<T>> action,
        CancellationToken cancellationToken);
}
