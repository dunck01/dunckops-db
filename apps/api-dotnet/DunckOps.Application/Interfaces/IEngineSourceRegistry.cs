using System.Text.Json;
using DunckOps.Domain.Entities;

namespace DunckOps.Application.Interfaces;

public interface IEngineSourceRegistry
{
    Task<EngineSource> RequireAsync(Guid companyId, string engine, JsonElement parameters, string operation,
        CancellationToken cancellationToken, Guid? expectedSourceId = null);
    Task<EngineSource> ReserveAsync(Guid companyId, Guid sourceId, string targetContainerId, string databaseName,
        CancellationToken cancellationToken, Guid? ownerExecutionId = null);
    Task FinalizeAsync(Guid companyId, Guid reservationSourceId, string containerId, CancellationToken cancellationToken);
    Task ReconcileAsync(Guid companyId, Guid reservationSourceId, CancellationToken cancellationToken);
}

public interface IQuotaMutationCommand
{
    Guid CompanyId { get; }
}

public interface ICompanyQuotaLock
{
    Task<ICompanyQuotaLease> AcquireAsync(Guid companyId, CancellationToken cancellationToken);
}

public interface ICompanyQuotaLease : IAsyncDisposable
{
    Task CommitAsync(CancellationToken cancellationToken);
}

public sealed record EngineRegistrationHost(string AgentId, string Name);
public sealed record EngineRegistrationInspection(string AgentId, string ContainerId, string Engine, string Scope, string DatabaseName);

public sealed record EngineContainerPresence(string AgentId, Guid CompanyId, string ContainerId, bool Present);

public interface IEngineRegistrationAgent
{
    Task<EngineContainerPresence> GetContainerPresenceAsync(Guid companyId, string containerId, CancellationToken cancellationToken)
        => Task.FromException<EngineContainerPresence>(new NotSupportedException("Container presence proof unavailable."));
    Task<EngineContainerPresence> GetContainerPresenceAsync(ServerAgentExecutionTarget target, string containerId, CancellationToken cancellationToken)
        => Task.FromException<EngineContainerPresence>(new NotSupportedException("Server-scoped container presence proof unavailable."));
    Task<EngineRegistrationHost> GetHostAsync(CancellationToken cancellationToken);
    Task<EngineRegistrationHost> GetHostAsync(ServerAgentExecutionTarget target, CancellationToken cancellationToken)
        => Task.FromException<EngineRegistrationHost>(new NotSupportedException("Server-scoped host registration unavailable."));
    Task<EngineRegistrationInspection> InspectAsync(Guid companyId, string containerId, string engine, string scope, string databaseName,
        CancellationToken cancellationToken, string purpose = "source");
    Task<EngineRegistrationInspection> InspectAsync(ServerAgentExecutionTarget target, string containerId, string engine, string scope, string databaseName,
        CancellationToken cancellationToken, string purpose = "source")
        => Task.FromException<EngineRegistrationInspection>(new NotSupportedException("Server-scoped source inspection unavailable."));
}
