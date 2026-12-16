using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

// Read-only and internal: no installation, credential distribution or state transition.
public sealed record InspectServerAgentPreparationCommand(Guid CompanyId, Guid UserId, Guid ServerId,
    Guid BindingId, Guid AttemptId) : IRequest<AgentDockerPreflightStatus>, IAuditableCommand
{
    public string ActionName => "server.agent.preparation.inspect";
    public string EntityType => "ServerAgentPreparationAttempt";
    public Guid? EntityId => AttemptId;
    public object? AuditMetadata => new { ServerId, BindingId, AttemptId };
    public object? AuditResultMetadata(object? response) => response is AgentDockerPreflightStatus status
        ? new { Status = status.ToString() } : null;
}

public sealed class InspectServerAgentPreparationCommandHandler(IApplicationDbContext context,
    IServerBootstrapDbContext bootstrapContext, IServerAgentDbContext agentContext,
    IAuthorizationService authorization, IEncryptionService encryption, IServerAgentPreparationPreflight preflight)
    : IRequestHandler<InspectServerAgentPreparationCommand, AgentDockerPreflightStatus>
{
    public async Task<AgentDockerPreflightStatus> Handle(InspectServerAgentPreparationCommand request, CancellationToken cancellationToken)
    {
        if (!await authorization.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
            throw new ForbiddenException();
        if (request.CompanyId == Guid.Empty || request.UserId == Guid.Empty || request.ServerId == Guid.Empty ||
            request.BindingId == Guid.Empty || request.AttemptId == Guid.Empty) throw Unavailable();

        var attempt = await agentContext.ServerAgentPreparationAttempts.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == request.AttemptId && x.CompanyId == request.CompanyId && x.ServerId == request.ServerId &&
            x.BindingId == request.BindingId && x.IsActive && x.State == "reserved", cancellationToken) ?? throw Unavailable();
        if (attempt.RequestedByUserId != request.UserId) throw new ForbiddenException();
        await ServerBootstrapGuard.EnsureResolvedAsync(bootstrapContext, request.CompanyId, request.ServerId, cancellationToken);
        if (!await MatchesSnapshot(request, attempt, cancellationToken)) throw Unavailable();
        var secret = await context.Secrets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == attempt.SshKeySecretId &&
            x.CompanyId == request.CompanyId && x.IsActive, cancellationToken) ?? throw Unavailable();

        var result = await preflight.InspectAsync(attempt.Host, attempt.SshPort, attempt.SshUser,
            encryption.Decrypt(secret.EncryptedValue), attempt.ExpectedFingerprint, cancellationToken);
        // Observations are discarded if their source changes while SSH is in progress.
        if (!await agentContext.ServerAgentPreparationAttempts.AsNoTracking().AnyAsync(x => x.Id == attempt.Id &&
                x.CompanyId == request.CompanyId && x.ServerId == request.ServerId && x.BindingId == request.BindingId &&
                x.RequestedByUserId == request.UserId && x.IsActive && x.State == "reserved" && x.Revision == attempt.Revision, cancellationToken) ||
            !await context.Secrets.AsNoTracking().AnyAsync(x => x.Id == secret.Id && x.CompanyId == request.CompanyId &&
                x.IsActive && x.EncryptedValue == secret.EncryptedValue, cancellationToken) ||
            !await MatchesSnapshot(request, attempt, cancellationToken)) return AgentDockerPreflightStatus.Unavailable;
        await ServerBootstrapGuard.EnsureResolvedAsync(bootstrapContext, request.CompanyId, request.ServerId, cancellationToken);
        return result;
    }

    private async Task<bool> MatchesSnapshot(InspectServerAgentPreparationCommand request,
        DunckOps.Domain.Entities.ServerAgentPreparationAttempt attempt, CancellationToken cancellationToken) =>
        attempt.SshUser == "db-pitr-agent" &&
        await context.Servers.AsNoTracking().AnyAsync(x => x.CompanyId == request.CompanyId && x.Id == request.ServerId && x.IsActive &&
            x.Host == attempt.Host && x.SshPort == attempt.SshPort && x.SshUser == attempt.SshUser &&
            x.SshKeySecretId == attempt.SshKeySecretId && x.HostKeyFingerprint == attempt.ExpectedFingerprint, cancellationToken) &&
        await agentContext.ServerAgentBindings.AsNoTracking().AnyAsync(x => x.CompanyId == request.CompanyId && x.ServerId == request.ServerId &&
            x.Id == request.BindingId && x.IsActive && x.State == "pending", cancellationToken) &&
        await bootstrapContext.ServerBootstrapOperations.AsNoTracking().AnyAsync(x => x.CompanyId == request.CompanyId &&
            x.ServerId == request.ServerId && x.State == ServerBootstrapState.Completed && x.ServiceKeySecretId == attempt.SshKeySecretId &&
            x.Host == attempt.Host && x.SshPort == attempt.SshPort && x.ExpectedFingerprint == attempt.ExpectedFingerprint, cancellationToken);

    private static BusinessException Unavailable() => new(LocalizedText.Select(
        "A preparação do agente não está disponível ou os dados do servidor foram alterados.",
        "Agent preparation is unavailable or the server details have changed."), "server.agent_preparation_unavailable");
}
