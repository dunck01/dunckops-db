using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

// Internal admission primitive only. The caller must not dispatch without a remote fencing protocol.
public sealed record ClaimServerAgentPreparationCommand(Guid CompanyId, Guid UserId, Guid ServerId,
    Guid BindingId, Guid AttemptId) : IRequest<ServerAgentPreparationClaim>, IAuditableCommand
{
    public string ActionName => "server.agent.preparation.claim";
    public string EntityType => "ServerAgentPreparationAttempt";
    public Guid? EntityId => AttemptId;
    public object? AuditMetadata => new { ServerId, BindingId, AttemptId };
    public object? AuditResultMetadata(object? response) => response is ServerAgentPreparationClaim result
        ? new { result.State, result.Claimed } : null;
}

// Claimed is a one-call admission result, never a reusable authorization token.
public sealed record ServerAgentPreparationClaim(string State, bool Claimed);

public sealed class ClaimServerAgentPreparationCommandHandler(IApplicationDbContext context,
    IServerBootstrapDbContext bootstrapContext, IServerAgentDbContext agentContext,
    IAuthorizationService authorization) : IRequestHandler<ClaimServerAgentPreparationCommand, ServerAgentPreparationClaim>
{
    public async Task<ServerAgentPreparationClaim> Handle(ClaimServerAgentPreparationCommand request, CancellationToken cancellationToken)
    {
        if (!await authorization.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
            throw new ForbiddenException();
        if (request.CompanyId == Guid.Empty || request.UserId == Guid.Empty || request.ServerId == Guid.Empty ||
            request.BindingId == Guid.Empty || request.AttemptId == Guid.Empty)
            throw new BusinessException(LocalizedText.Select("Dados da preparação do agente inválidos.", "Invalid agent preparation data."),
                "server.agent_preparation_invalid");

        var attempt = await agentContext.ServerAgentPreparationAttempts.SingleOrDefaultAsync(x =>
            x.Id == request.AttemptId && x.CompanyId == request.CompanyId && x.ServerId == request.ServerId &&
            x.BindingId == request.BindingId && x.IsActive, cancellationToken) ?? throw Unavailable();
        if (attempt.RequestedByUserId != request.UserId) throw new ForbiddenException();
        if (attempt.State != "reserved") return new ServerAgentPreparationClaim(attempt.State, false);

        var server = await context.Servers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == attempt.ServerId &&
            x.CompanyId == request.CompanyId && x.IsActive, cancellationToken) ?? throw Unavailable();
        var binding = await agentContext.ServerAgentBindings.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == attempt.BindingId && x.CompanyId == request.CompanyId && x.ServerId == attempt.ServerId &&
            x.IsActive && x.State == "pending", cancellationToken) ?? throw Unavailable();
        await ServerBootstrapGuard.EnsureResolvedAsync(bootstrapContext, request.CompanyId, attempt.ServerId, cancellationToken);
        if (server.Host != attempt.Host || server.SshPort != attempt.SshPort || server.SshUser != attempt.SshUser ||
            server.SshUser != "db-pitr-agent" || server.SshKeySecretId != attempt.SshKeySecretId ||
            server.HostKeyFingerprint != attempt.ExpectedFingerprint ||
            !await bootstrapContext.ServerBootstrapOperations.AsNoTracking().AnyAsync(x =>
                x.CompanyId == request.CompanyId && x.ServerId == attempt.ServerId && x.State == ServerBootstrapState.Completed &&
                x.ServiceKeySecretId == attempt.SshKeySecretId && x.Host == attempt.Host && x.SshPort == attempt.SshPort &&
                x.ExpectedFingerprint == attempt.ExpectedFingerprint, cancellationToken) ||
            !await context.Secrets.AsNoTracking().AnyAsync(x => x.Id == attempt.SshKeySecretId &&
                x.CompanyId == request.CompanyId && x.IsActive, cancellationToken) ||
            !await agentContext.ServerAgentCredentials.AsNoTracking().AnyAsync(x => x.Id == binding.CredentialId &&
                x.CompanyId == request.CompanyId && x.IsActive, cancellationToken))
            throw Unavailable();

        attempt.MarkDispatching();
        try { await agentContext.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException)
        {
            agentContext.DetachAttempt(attempt);
            var current = await agentContext.ServerAgentPreparationAttempts.AsNoTracking().SingleOrDefaultAsync(x =>
                x.Id == request.AttemptId && x.CompanyId == request.CompanyId && x.ServerId == request.ServerId &&
                x.BindingId == request.BindingId && x.RequestedByUserId == request.UserId && x.IsActive, cancellationToken);
            if (current == null) throw Unavailable();
            return new ServerAgentPreparationClaim(current.State, false);
        }
        catch
        {
            // Commit outcome may be unknown. Never grant a claim on error or retry during auditing.
            agentContext.DetachAttempt(attempt);
            throw;
        }
        return new ServerAgentPreparationClaim(attempt.State, true);
    }

    private static BusinessException Unavailable() => new(LocalizedText.Select(
        "A preparação do agente não está disponível ou os dados do servidor foram alterados.",
        "Agent preparation is unavailable or the server details have changed."), "server.agent_preparation_unavailable");
}
