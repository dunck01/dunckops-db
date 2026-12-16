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

// Internal experimental activation: proves agent identity over the SSH loopback tunnel and atomically activates the binding.
public sealed record ActivateServerAgentBindingCommand(Guid CompanyId, Guid UserId, Guid ServerId,
    Guid BindingId, Guid AttemptId) : IRequest<ActivateServerAgentBindingResult>, IAuditableCommand
{
    public string ActionName => "server.agent.binding.activate";
    public string EntityType => "ServerAgentBinding";
    public Guid? EntityId => BindingId;
    public object? AuditMetadata => new { ServerId, BindingId, AttemptId };
    public object? AuditResultMetadata(object? response) => response is ActivateServerAgentBindingResult result
        ? new { result.BindingState, result.AttemptState, result.Activated } : null;
}

public sealed record ActivateServerAgentBindingResult(string BindingState, string AttemptState, bool Activated);

public sealed class ActivateServerAgentBindingCommandHandler(IApplicationDbContext context,
    IServerBootstrapDbContext bootstrapContext, IServerAgentDbContext agentContext, IAuthorizationService authorization,
    IEncryptionService encryption, IServerAgentIdentityProbe probe)
    : IRequestHandler<ActivateServerAgentBindingCommand, ActivateServerAgentBindingResult>
{
    public async Task<ActivateServerAgentBindingResult> Handle(ActivateServerAgentBindingCommand request, CancellationToken cancellationToken)
    {
        if (!await authorization.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
            throw new ForbiddenException();
        if (request.CompanyId == Guid.Empty || request.UserId == Guid.Empty || request.ServerId == Guid.Empty ||
            request.BindingId == Guid.Empty || request.AttemptId == Guid.Empty)
            throw new BusinessException(LocalizedText.Select("Dados da ativação do agente inválidos.", "Invalid agent activation data."),
                "server.agent_activation_invalid");

        var attempt = await agentContext.ServerAgentPreparationAttempts.SingleOrDefaultAsync(x => x.Id == request.AttemptId &&
            x.CompanyId == request.CompanyId && x.ServerId == request.ServerId && x.BindingId == request.BindingId && x.IsActive,
            cancellationToken) ?? throw Unavailable();
        if (attempt.RequestedByUserId != request.UserId) throw new ForbiddenException();

        var binding = await agentContext.ServerAgentBindings.SingleOrDefaultAsync(x => x.Id == request.BindingId &&
            x.CompanyId == request.CompanyId && x.ServerId == request.ServerId && x.IsActive, cancellationToken)
            ?? throw Unavailable();

        if (attempt.State == "verified" && binding.State == "active")
            return new ActivateServerAgentBindingResult(binding.State, attempt.State, true);
        if (attempt.State != "agent_launched" || binding.State != "pending")
            return new ActivateServerAgentBindingResult(binding.State, attempt.State, false);

        var sshSecret = await context.Secrets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == attempt.SshKeySecretId &&
            x.CompanyId == request.CompanyId && x.IsActive, cancellationToken) ?? throw Unavailable();
        var credential = await agentContext.ServerAgentCredentials.AsNoTracking().SingleOrDefaultAsync(x => x.Id == binding.CredentialId &&
            x.CompanyId == request.CompanyId && x.IsActive, cancellationToken) ?? throw Unavailable();
        if (!await SnapshotMatches(request, attempt, binding, sshSecret, credential, cancellationToken))
            throw Unavailable();

        try
        {
            var verified = await probe.VerifyAsync(attempt.Host, attempt.SshPort, attempt.SshUser,
                encryption.Decrypt(sshSecret.EncryptedValue), attempt.ExpectedFingerprint, encryption.Decrypt(credential.EncryptedValue),
                binding.AgentInstanceId, request.CompanyId, attempt.ServerId, binding.Id, attempt.LaunchExecutionId ?? attempt.Id, cancellationToken);
            if (verified && await SnapshotMatches(request, attempt, binding, sshSecret, credential, cancellationToken))
            {
                attempt.MarkVerified();
                binding.Activate();
            }
            else
            {
                attempt.RequireReconciliation();
                binding.RequireReconciliation();
            }

            await agentContext.SaveChangesAsync(CancellationToken.None);
            return new ActivateServerAgentBindingResult(binding.State, attempt.State, binding.State == "active" && attempt.State == "verified");
        }
        catch (DbUpdateConcurrencyException)
        {
            agentContext.DetachAttempt(attempt);
            agentContext.DetachBinding(binding);
            var currentAttempt = await agentContext.ServerAgentPreparationAttempts.AsNoTracking().SingleOrDefaultAsync(x =>
                x.Id == request.AttemptId && x.CompanyId == request.CompanyId && x.ServerId == request.ServerId &&
                x.BindingId == request.BindingId && x.RequestedByUserId == request.UserId && x.IsActive, CancellationToken.None) ?? throw Unavailable();
            var currentBinding = await agentContext.ServerAgentBindings.AsNoTracking().SingleOrDefaultAsync(x =>
                x.Id == request.BindingId && x.CompanyId == request.CompanyId && x.ServerId == request.ServerId && x.IsActive, CancellationToken.None)
                ?? throw Unavailable();
            return new ActivateServerAgentBindingResult(currentBinding.State, currentAttempt.State,
                currentBinding.State == "active" && currentAttempt.State == "verified");
        }
        catch
        {
            agentContext.DetachAttempt(attempt);
            agentContext.DetachBinding(binding);
            throw;
        }
    }

    private async Task<bool> SnapshotMatches(ActivateServerAgentBindingCommand request, ServerAgentPreparationAttempt attempt,
        ServerAgentBinding binding, Secret sshSecret, ServerAgentCredential credential, CancellationToken cancellationToken) =>
        attempt.State == "agent_launched" && binding.State == "pending" && attempt.SshUser == "db-pitr-agent" &&
        await agentContext.ServerAgentPreparationAttempts.AsNoTracking().AnyAsync(x => x.Id == attempt.Id &&
            x.CompanyId == request.CompanyId && x.ServerId == request.ServerId && x.BindingId == request.BindingId &&
            x.RequestedByUserId == request.UserId && x.IsActive && x.State == "agent_launched" && x.Revision == attempt.Revision, cancellationToken) &&
        await agentContext.ServerAgentBindings.AsNoTracking().AnyAsync(x => x.Id == binding.Id && x.CompanyId == request.CompanyId &&
            x.ServerId == attempt.ServerId && x.IsActive && x.State == "pending" && x.Revision == binding.Revision &&
            x.CredentialId == credential.Id && x.AgentInstanceId == binding.AgentInstanceId, cancellationToken) &&
        await context.Servers.AsNoTracking().AnyAsync(x => x.Id == attempt.ServerId && x.CompanyId == request.CompanyId && x.IsActive &&
            x.Host == attempt.Host && x.SshPort == attempt.SshPort && x.SshUser == attempt.SshUser &&
            x.SshKeySecretId == attempt.SshKeySecretId && x.HostKeyFingerprint == attempt.ExpectedFingerprint, cancellationToken) &&
        await context.Secrets.AsNoTracking().AnyAsync(x => x.Id == sshSecret.Id && x.CompanyId == request.CompanyId &&
            x.IsActive && x.EncryptedValue == sshSecret.EncryptedValue, cancellationToken) &&
        await agentContext.ServerAgentCredentials.AsNoTracking().AnyAsync(x => x.Id == credential.Id && x.CompanyId == request.CompanyId &&
            x.IsActive && x.EncryptedValue == credential.EncryptedValue, cancellationToken) &&
        await bootstrapContext.ServerBootstrapOperations.AsNoTracking().AnyAsync(x => x.CompanyId == request.CompanyId &&
            x.ServerId == attempt.ServerId && x.State == ServerBootstrapState.Completed && x.ServiceKeySecretId == attempt.SshKeySecretId &&
            x.Host == attempt.Host && x.SshPort == attempt.SshPort && x.ExpectedFingerprint == attempt.ExpectedFingerprint, cancellationToken) &&
        !await bootstrapContext.ServerBootstrapOperations.AsNoTracking().AnyAsync(x => x.CompanyId == request.CompanyId &&
            x.ServerId == attempt.ServerId && x.State != ServerBootstrapState.Completed, cancellationToken);

    private static BusinessException Unavailable() => new(LocalizedText.Select(
        "A ativação do agente não está disponível ou os dados do servidor foram alterados.",
        "Agent activation is unavailable or the server details have changed."), "server.agent_activation_unavailable");
}
