using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using MediatR;

namespace DunckOps.Application.Queries.ControlPlane;

public sealed record ProbeServerHostKeyQuery(Guid CompanyId, Guid UserId, string Host, int Port) : IRequest<SshHostKeyProbeResult>;

public sealed class ProbeServerHostKeyQueryHandler(
    IAuthorizationService authorization, ISshHostKeyProbe probe) : IRequestHandler<ProbeServerHostKeyQuery, SshHostKeyProbeResult>
{
    public async Task<SshHostKeyProbeResult> Handle(ProbeServerHostKeyQuery request, CancellationToken cancellationToken)
    {
        if (!await authorization.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
            throw new ForbiddenException();

        return await probe.ProbeAsync(request.Host, request.Port, cancellationToken);
    }
}
