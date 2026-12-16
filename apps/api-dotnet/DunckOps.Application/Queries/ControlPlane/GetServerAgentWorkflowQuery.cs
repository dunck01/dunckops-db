using DunckOps.Application.Services;
using MediatR;

namespace DunckOps.Application.Queries.ControlPlane;

public sealed record GetServerAgentWorkflowQuery(Guid CompanyId, Guid UserId, Guid ServerId) : IRequest<ServerAgentWorkflowOverview>;
public sealed class GetServerAgentWorkflowQueryHandler(ServerAgentWorkflowService service)
    : IRequestHandler<GetServerAgentWorkflowQuery, ServerAgentWorkflowOverview>
{
    public Task<ServerAgentWorkflowOverview> Handle(GetServerAgentWorkflowQuery request, CancellationToken ct) =>
        service.OverviewAsync(request.CompanyId, request.UserId, request.ServerId, ct);
}
