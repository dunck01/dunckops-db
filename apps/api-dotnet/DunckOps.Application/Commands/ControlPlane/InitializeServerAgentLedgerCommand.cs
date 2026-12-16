using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using System.Text.Json.Serialization;

namespace DunckOps.Application.Commands.ControlPlane;

// Internal experimental operation: initializes only the remote control ledger, never the agent.
public sealed record InitializeServerAgentLedgerCommand(Guid CompanyId, Guid UserId, Guid ServerId, Guid BindingId,
    Guid AttemptId, [property: JsonIgnore] string? RootPrivateKey, [property: JsonIgnore] string? RootPassword, bool UseSavedSshAccess = false)
    : IRequest<InitializeServerAgentLedgerResult>, IAuditableCommand
{
    public string ActionName => "server.agent.ledger.initialize";
    public string EntityType => "ServerAgentPreparationAttempt";
    public Guid? EntityId => AttemptId;
    public object? AuditMetadata => new { ServerId, BindingId, AttemptId, UseSavedSshAccess };
    public object? AuditResultMetadata(object? response) => response is InitializeServerAgentLedgerResult result
        ? new { result.State } : null;
    public override string ToString() => nameof(InitializeServerAgentLedgerCommand);
}

public sealed record InitializeServerAgentLedgerResult(string State);

public sealed class InitializeServerAgentLedgerCommandHandler(IApplicationDbContext context,
    IServerBootstrapDbContext bootstrapContext, IServerAgentDbContext agentContext,
    IAuthorizationService authorization, IMediator mediator, IAgentPreparationLedger ledger, IAgentContainerLauncher keyValidator,
    IEncryptionService encryption, IAgentAdministrativeAccessProbe accessProbe)
    : IRequestHandler<InitializeServerAgentLedgerCommand, InitializeServerAgentLedgerResult>
{
    public async Task<InitializeServerAgentLedgerResult> Handle(InitializeServerAgentLedgerCommand request, CancellationToken cancellationToken)
    {
        if (!await authorization.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
            throw new ForbiddenException();
        var hasKey = !string.IsNullOrWhiteSpace(request.RootPrivateKey);
        var hasPassword = !string.IsNullOrEmpty(request.RootPassword);
        if (request.CompanyId == Guid.Empty || request.UserId == Guid.Empty || request.ServerId == Guid.Empty ||
            request.BindingId == Guid.Empty || request.AttemptId == Guid.Empty ||
            (request.UseSavedSshAccess ? request.RootPrivateKey != null || request.RootPassword != null : hasKey == hasPassword) ||
            request.RootPrivateKey?.Length > 32768 || request.RootPassword?.Length > 500)
            throw new BusinessException(LocalizedText.Select("Dados de acesso administrativo inválidos.", "Invalid administrative access details."),
                "server.agent_ledger_invalid_access");

        if (hasKey && !keyValidator.IsValidPrivateKey(request.RootPrivateKey!))
            throw new BusinessException(LocalizedText.Select(
                "A chave privada administrativa é inválida ou não é suportada.",
                "The administrative private key is invalid or unsupported."), "server.agent_invalid_private_key");

        // Privilege inspection is read-only and occurs before claiming a remote mutation.
        var savedAccess = request.UseSavedSshAccess
            ? await ServerAgentSavedAccessResolver.RequireReadyAsync(context, bootstrapContext, agentContext, encryption, accessProbe,
                request.CompanyId, request.UserId, request.ServerId, request.BindingId, request.AttemptId, cancellationToken)
            : null;
        if (!request.UseSavedSshAccess)
        {
            var registered = await ServerAgentSavedAccessResolver.LoadAsync(context, bootstrapContext, agentContext, encryption,
                request.CompanyId, request.UserId, request.ServerId, request.BindingId, request.AttemptId, cancellationToken);
            await ServerAgentSavedAccessResolver.RequireTemporaryRootAsync(accessProbe, registered.Host, registered.Port,
                request.RootPrivateKey, request.RootPassword, registered.Fingerprint, cancellationToken);
        }
        // Claim must be committed before sending a mutating command. Replays never receive another claim.
        var claim = await mediator.Send(new ClaimServerAgentPreparationCommand(request.CompanyId, request.UserId,
            request.ServerId, request.BindingId, request.AttemptId), cancellationToken);
        if (!claim.Claimed) return new InitializeServerAgentLedgerResult(claim.State);

        ServerAgentPreparationAttempt? attempt = null;
        try
        {
            attempt = await agentContext.ServerAgentPreparationAttempts.SingleAsync(x => x.Id == request.AttemptId &&
                x.CompanyId == request.CompanyId && x.ServerId == request.ServerId && x.BindingId == request.BindingId &&
                x.RequestedByUserId == request.UserId && x.IsActive, cancellationToken);
            var binding = await agentContext.ServerAgentBindings.AsNoTracking().SingleAsync(x => x.Id == request.BindingId &&
                x.CompanyId == request.CompanyId && x.ServerId == request.ServerId && x.IsActive && x.State == "pending", cancellationToken);
            if (attempt.State != "dispatching" || savedAccess != null && (!savedAccess.Matches(attempt) ||
                !await savedAccess.SecretStillMatchesAsync(context, request.CompanyId, cancellationToken)) ||
                !await SnapshotMatches(request, attempt, binding, cancellationToken))
            {
                if (attempt.State == "dispatching")
                {
                    attempt.RequireReconciliation();
                    await agentContext.SaveChangesAsync(CancellationToken.None);
                }
                return new InitializeServerAgentLedgerResult(attempt.State);
            }

            var outcome = await ledger.InitializeAsync(attempt.Host, attempt.SshPort, savedAccess?.PrivateKey ?? request.RootPrivateKey,
                request.RootPassword, attempt.ExpectedFingerprint, binding.Id, binding.AgentInstanceId, cancellationToken, savedAccess?.Execution);
            if (outcome == AgentPreparationLedgerOutcome.Ready &&
                (savedAccess == null || await savedAccess.SecretStillMatchesAsync(context, request.CompanyId, cancellationToken)) &&
                await SnapshotMatches(request, attempt, binding, cancellationToken))
                attempt.MarkLedgerReady();
            else
                attempt.RequireReconciliation();
            await agentContext.SaveChangesAsync(CancellationToken.None);
            return new InitializeServerAgentLedgerResult(attempt.State);
        }
        catch
        {
            // The command may have reached the host, or the database commit may be unknown.
            // Never retry automatically or let auditing retry a tracked update.
            if (attempt is { State: "dispatching" })
            {
                try
                {
                    attempt.RequireReconciliation();
                    await agentContext.SaveChangesAsync(CancellationToken.None);
                }
                catch { /* Persisted dispatching state also blocks replay. */ }
            }
            if (attempt != null) agentContext.DetachAttempt(attempt);
            throw;
        }
    }

    private async Task<bool> SnapshotMatches(InitializeServerAgentLedgerCommand request, ServerAgentPreparationAttempt attempt,
        ServerAgentBinding binding, CancellationToken cancellationToken) =>
        attempt.State == "dispatching" && attempt.SshUser == "db-pitr-agent" &&
        await agentContext.ServerAgentPreparationAttempts.AsNoTracking().AnyAsync(x => x.Id == attempt.Id &&
            x.CompanyId == request.CompanyId && x.ServerId == request.ServerId && x.BindingId == request.BindingId &&
            x.RequestedByUserId == request.UserId && x.IsActive && x.State == attempt.State && x.Revision == attempt.Revision, cancellationToken) &&
        await context.Servers.AsNoTracking().AnyAsync(x => x.Id == attempt.ServerId && x.CompanyId == request.CompanyId && x.IsActive &&
            x.Host == attempt.Host && x.SshPort == attempt.SshPort && x.SshUser == attempt.SshUser &&
            x.SshKeySecretId == attempt.SshKeySecretId && x.HostKeyFingerprint == attempt.ExpectedFingerprint, cancellationToken) &&
        await agentContext.ServerAgentBindings.AsNoTracking().AnyAsync(x => x.Id == binding.Id && x.CompanyId == request.CompanyId &&
            x.ServerId == attempt.ServerId && x.IsActive && x.State == "pending" && x.Revision == binding.Revision &&
            x.CredentialId == binding.CredentialId && x.AgentInstanceId == binding.AgentInstanceId, cancellationToken) &&
        await context.Secrets.AsNoTracking().AnyAsync(x => x.Id == attempt.SshKeySecretId && x.CompanyId == request.CompanyId && x.IsActive, cancellationToken) &&
        await agentContext.ServerAgentCredentials.AsNoTracking().AnyAsync(x => x.Id == binding.CredentialId &&
            x.CompanyId == request.CompanyId && x.IsActive, cancellationToken) &&
        await bootstrapContext.ServerBootstrapOperations.AsNoTracking().AnyAsync(x => x.CompanyId == request.CompanyId &&
            x.ServerId == attempt.ServerId && x.State == ServerBootstrapState.Completed && x.ServiceKeySecretId == attempt.SshKeySecretId &&
            x.Host == attempt.Host && x.SshPort == attempt.SshPort && x.ExpectedFingerprint == attempt.ExpectedFingerprint, cancellationToken) &&
        !await bootstrapContext.ServerBootstrapOperations.AsNoTracking().AnyAsync(x => x.CompanyId == request.CompanyId &&
            x.ServerId == attempt.ServerId && x.State != ServerBootstrapState.Completed, cancellationToken);
}
