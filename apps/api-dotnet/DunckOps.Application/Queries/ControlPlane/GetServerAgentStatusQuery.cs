using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.ControlPlane;

public sealed record ServerAgentStatusDto(
    Guid ServerId,
    Guid? BindingId,
    string? BindingState,
    Guid? AgentInstanceId,
    long? BindingRevision,
    Guid? AttemptId,
    string? AttemptState,
    long? AttemptRevision,
    ServerAgentReviewDto? Review = null);

public sealed record GetServerAgentStatusQuery(Guid CompanyId, Guid UserId, Guid ServerId) : IRequest<ServerAgentStatusDto>;

public sealed class GetServerAgentStatusQueryHandler(IApplicationDbContext context, IServerAgentDbContext agents, IAuthorizationService authorization)
    : IRequestHandler<GetServerAgentStatusQuery, ServerAgentStatusDto>
{
    public async Task<ServerAgentStatusDto> Handle(GetServerAgentStatusQuery request, CancellationToken cancellationToken)
    {
        if (request.CompanyId == Guid.Empty || request.UserId == Guid.Empty || request.ServerId == Guid.Empty)
            throw new ForbiddenException();
        if (!await authorization.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
            throw new ForbiddenException();
        if (!await context.Servers.AsNoTracking().AnyAsync(s => s.CompanyId == request.CompanyId && s.Id == request.ServerId && s.IsActive, cancellationToken))
            throw new NotFoundException(LocalizedText.Select("Servidor não encontrado.", "Server not found."), "server.not_found");

        var binding = await agents.ServerAgentBindings.AsNoTracking().Where(b =>
            b.CompanyId == request.CompanyId && b.ServerId == request.ServerId && b.IsActive)
            .OrderByDescending(b => b.State != "revoked").ThenByDescending(b => b.CreatedAt).FirstOrDefaultAsync(cancellationToken);
        if (binding is null)
            return new ServerAgentStatusDto(request.ServerId, null, null, null, null, null, null, null);

        var attempt = await agents.ServerAgentPreparationAttempts.AsNoTracking().SingleOrDefaultAsync(a =>
            a.CompanyId == request.CompanyId && a.ServerId == request.ServerId && a.BindingId == binding.Id && a.IsActive, cancellationToken);
        var needsReview = binding.State == "reconciliation_required" || attempt?.State is
            "reconciliation_required" or "dispatching" or "runtime_installing" or "credential_dispatching" or "agent_launching";
        var review = needsReview
            ? await ServerAgentReviewResolver.LoadAsync(context, request.CompanyId, request.UserId, binding, attempt, cancellationToken)
            : null;
        return new ServerAgentStatusDto(request.ServerId, binding.Id, binding.State, binding.AgentInstanceId, binding.Revision,
            attempt?.Id, attempt?.State, attempt?.Revision, review);
    }
}
