using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using MediatR;

namespace DunckOps.Application.Queries.ControlPlane;

public sealed record CheckServerAgentSavedAccessQuery(Guid CompanyId, Guid UserId, Guid ServerId, Guid BindingId, Guid AttemptId)
    : IRequest<CheckServerAgentSavedAccessResult>;
public sealed record CheckServerAgentSavedAccessResult(string Status);

public sealed class CheckServerAgentSavedAccessQueryHandler(IApplicationDbContext context, IServerBootstrapDbContext bootstrap,
    IServerAgentDbContext agents, IAuthorizationService authorization, IEncryptionService encryption, IAgentAdministrativeAccessProbe probe)
    : IRequestHandler<CheckServerAgentSavedAccessQuery, CheckServerAgentSavedAccessResult>
{
    public async Task<CheckServerAgentSavedAccessResult> Handle(CheckServerAgentSavedAccessQuery request, CancellationToken ct)
    {
        if (!await authorization.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", ct)) throw new ForbiddenException();
        var access = await ServerAgentSavedAccessResolver.LoadAsync(context, bootstrap, agents, encryption,
            request.CompanyId, request.UserId, request.ServerId, request.BindingId, request.AttemptId, ct, allowReconciliation: true);
        var status = await probe.CheckAsync(access.Host, access.Port, access.Execution.User, access.PrivateKey, access.Fingerprint, ct);
        return new(status switch
        {
            AgentAdministrativeAccessStatus.Ready => "ready",
            AgentAdministrativeAccessStatus.AdditionalAccessRequired => "additional_access_required",
            _ => "unavailable"
        });
    }
}
