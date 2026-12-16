using MediatR;
using Microsoft.Extensions.Configuration;

namespace DunckOps.Application.Queries.ControlPlane;

// Experimental engines exposed in the UI only when the operator opted in on this server.
public sealed record GetEngineSurfaceQuery : IRequest<EngineSurfaceResponse>;

public sealed record EngineSurfaceResponse(IReadOnlyList<string> ExperimentalEngines);

public sealed class GetEngineSurfaceQueryHandler : IRequestHandler<GetEngineSurfaceQuery, EngineSurfaceResponse>
{
    // Apache Cassandra became a public engine; no engine is currently experimental.
    private static readonly string[] UiExperimentalEngines = [];

    public Task<EngineSurfaceResponse> Handle(GetEngineSurfaceQuery request, CancellationToken cancellationToken) =>
        Task.FromResult(new EngineSurfaceResponse(UiExperimentalEngines));
}
