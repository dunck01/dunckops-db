using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using MediatR;

namespace DunckOps.Application.Queries.ControlPlane;

public sealed record GetProvisioningCapabilitiesQuery(Guid CompanyId, Guid UserId)
    : IRequest<IReadOnlyDictionary<string, EngineProvisioningCapability>>;

public sealed class GetProvisioningCapabilitiesQueryHandler(
    IAuthorizationService authorization, IEngineProvisioningCapabilities capabilities)
    : IRequestHandler<GetProvisioningCapabilitiesQuery, IReadOnlyDictionary<string, EngineProvisioningCapability>>
{
    public async Task<IReadOnlyDictionary<string, EngineProvisioningCapability>> Handle(
        GetProvisioningCapabilitiesQuery request, CancellationToken cancellationToken)
    {
        if (!await authorization.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
            throw new ForbiddenException();
        return await capabilities.GetAsync(request.CompanyId, cancellationToken);
    }
}
