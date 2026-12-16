namespace DunckOps.Application.Interfaces;

public sealed record RemotePostgresTarget(ServerAgentExecutionTarget Agent, Guid OperationId, Guid ProjectId,
    string Name, string Image, string Major, string Password, bool IncludeSchema = false)
{
    public override string ToString() => nameof(RemotePostgresTarget);
}
public sealed record RemotePostgresSchema(string Name, int TableCount);
public sealed record RemotePostgresInspection(string Database, string User, string Version,
    IReadOnlyList<RemotePostgresSchema> Schemas, bool Truncated);
public sealed record RemotePostgresProof(Guid OperationId, string ContainerId, int Port, string Major,
    RemotePostgresInspection? Inspection = null);

public interface IRemotePostgresProvisioner
{
    Task<RemotePostgresProof?> ExecuteAsync(RemotePostgresTarget target, bool inspectOnly, CancellationToken ct);
}
