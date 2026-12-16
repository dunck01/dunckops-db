using DunckOps.Application.Interfaces;
using MediatR;

namespace DunckOps.Application.Queries.ControlPlane;

public record GetLocalEnvironmentStatusQuery : IRequest<LocalEnvironmentStatusDto>;

public sealed class GetLocalEnvironmentStatusQueryHandler : IRequestHandler<GetLocalEnvironmentStatusQuery, LocalEnvironmentStatusDto>
{
    private readonly ILocalEnvironmentProbe _probe;

    public GetLocalEnvironmentStatusQueryHandler(ILocalEnvironmentProbe probe)
    {
        _probe = probe;
    }

    public Task<LocalEnvironmentStatusDto> Handle(GetLocalEnvironmentStatusQuery request, CancellationToken cancellationToken)
    {
        return _probe.GetStatusAsync(cancellationToken);
    }
}
