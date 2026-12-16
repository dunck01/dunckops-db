using System.Text.Json.Serialization;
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

// Internal experimental operation: persists launch intent and starts the digest-pinned container without activating the binding.
public sealed record LaunchServerAgentCommand(Guid CompanyId, Guid UserId, Guid ServerId, Guid BindingId,
    Guid AttemptId, [property: JsonIgnore] string? RootPrivateKey, [property: JsonIgnore] string? RootPassword, bool UseSavedSshAccess = false,
    [property: JsonIgnore] ApprovedAgentRelease? ExpectedRelease = null)
    : IRequest<LaunchServerAgentResult>, IAuditableCommand
{
    public string ActionName => "server.agent.container.launch";
    public string EntityType => "ServerAgentPreparationAttempt";
    public Guid? EntityId => AttemptId;
    public object? AuditMetadata => new { ServerId, BindingId, AttemptId, UseSavedSshAccess };
    public object? AuditResultMetadata(object? response) => response is LaunchServerAgentResult result
        ? new { result.State } : null;
    public override string ToString() => nameof(LaunchServerAgentCommand);
}

public sealed record LaunchServerAgentResult(string State, string? Code = null);

public sealed class LaunchServerAgentCommandHandler(IApplicationDbContext context,
    IServerBootstrapDbContext bootstrapContext, IServerAgentDbContext agentContext, IAuthorizationService authorization,
    IAgentContainerLauncher launcher, IEncryptionService encryption, IAgentAdministrativeAccessProbe accessProbe)
    : IRequestHandler<LaunchServerAgentCommand, LaunchServerAgentResult>
{
    public async Task<LaunchServerAgentResult> Handle(LaunchServerAgentCommand request, CancellationToken cancellationToken)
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

        var attempt = await agentContext.ServerAgentPreparationAttempts.SingleOrDefaultAsync(x => x.Id == request.AttemptId &&
            x.CompanyId == request.CompanyId && x.ServerId == request.ServerId && x.BindingId == request.BindingId && x.IsActive,
            cancellationToken) ?? throw Unavailable();
        if (attempt.RequestedByUserId != request.UserId) throw new ForbiddenException();
        if (attempt.State != "credential_staged") return new LaunchServerAgentResult(attempt.State);
        if (!launcher.IsApprovedReleaseConfigured)
            throw new BusinessException(LocalizedText.Select(
                "A imagem aprovada do agente não está configurada. Defina o digest e a versão antes de iniciar.",
                "The approved agent image is not configured. Set the digest and version before launching."),
                "server.agent_release_not_configured");

        // Parse before persisting dispatch intent: an invalid key cannot have reached SSH.
        if (hasKey && !launcher.IsValidPrivateKey(request.RootPrivateKey!))
            throw new BusinessException(LocalizedText.Select(
                "A chave privada administrativa é inválida ou não é suportada.",
                "The administrative private key is invalid or unsupported."),
                "server.agent_invalid_private_key");

        var binding = await agentContext.ServerAgentBindings.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.BindingId &&
            x.CompanyId == request.CompanyId && x.ServerId == request.ServerId && x.IsActive && x.State == "pending", cancellationToken)
            ?? throw Unavailable();
        var credential = await agentContext.ServerAgentCredentials.AsNoTracking().SingleOrDefaultAsync(x => x.Id == binding.CredentialId &&
            x.CompanyId == request.CompanyId && x.IsActive, cancellationToken) ?? throw Unavailable();
        if (!await SnapshotMatches(request, attempt, binding, credential, cancellationToken)) throw Unavailable();

        var savedAccess = request.UseSavedSshAccess
            ? await ServerAgentSavedAccessResolver.RequireReadyAsync(context, bootstrapContext, agentContext, encryption, accessProbe,
                request.CompanyId, request.UserId, request.ServerId, request.BindingId, request.AttemptId, cancellationToken)
            : null;
        if (savedAccess != null && (!savedAccess.Matches(attempt) ||
            !await savedAccess.SecretStillMatchesAsync(context, request.CompanyId, cancellationToken))) throw Unavailable();
        if (savedAccess == null) await ServerAgentSavedAccessResolver.RequireTemporaryRootAsync(accessProbe, attempt.Host, attempt.SshPort,
            request.RootPrivateKey, request.RootPassword, attempt.ExpectedFingerprint, cancellationToken);
        if (!await SnapshotMatches(request, attempt, binding, credential, cancellationToken)) throw Unavailable();

        attempt.MarkAgentLaunching();
        try { await agentContext.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException)
        {
            agentContext.DetachAttempt(attempt);
            var current = await agentContext.ServerAgentPreparationAttempts.AsNoTracking().SingleOrDefaultAsync(x =>
                x.Id == request.AttemptId && x.CompanyId == request.CompanyId && x.ServerId == request.ServerId &&
                x.BindingId == request.BindingId && x.RequestedByUserId == request.UserId && x.IsActive, cancellationToken) ?? throw Unavailable();
            return new LaunchServerAgentResult(current.State);
        }
        catch { agentContext.DetachAttempt(attempt); throw; }

        try
        {
            if (savedAccess != null && !await savedAccess.SecretStillMatchesAsync(context, request.CompanyId, cancellationToken) ||
                !await SnapshotMatches(request, attempt, binding, credential, cancellationToken))
            {
                attempt.RequireReconciliation();
                await agentContext.SaveChangesAsync(CancellationToken.None);
                return new LaunchServerAgentResult(attempt.State);
            }

            var outcome = await launcher.LaunchAsync(attempt.Host, attempt.SshPort, savedAccess?.PrivateKey ?? request.RootPrivateKey, request.RootPassword,
                attempt.ExpectedFingerprint, binding.Id, binding.AgentInstanceId, attempt.LaunchExecutionId ?? attempt.Id, cancellationToken,
                savedAccess?.Execution, request.ExpectedRelease);
            string? code = null;
            if (outcome == AgentContainerLaunchOutcome.LaunchedUnverified &&
                (savedAccess == null || await savedAccess.SecretStillMatchesAsync(context, request.CompanyId, cancellationToken)) &&
                await SnapshotMatches(request, attempt, binding, credential, cancellationToken))
                attempt.MarkAgentLaunched();
            else if (outcome == AgentContainerLaunchOutcome.ImageUnavailable &&
                (savedAccess == null || await savedAccess.SecretStillMatchesAsync(context, request.CompanyId, cancellationToken)) &&
                await SnapshotMatches(request, attempt, binding, credential, cancellationToken))
            {
                attempt.ReleaseUnstartedLaunch();
                code = "server.agent_image_unavailable";
            }
            else
                attempt.RequireReconciliation();
            await agentContext.SaveChangesAsync(CancellationToken.None);
            return new LaunchServerAgentResult(attempt.State, code);
        }
        catch
        {
            if (attempt.State == "agent_launching")
            {
                try { attempt.RequireReconciliation(); await agentContext.SaveChangesAsync(CancellationToken.None); }
                catch { /* Persisted agent_launching state remains conservative. */ }
            }
            agentContext.DetachAttempt(attempt);
            throw;
        }
    }

    internal async Task<bool> SnapshotMatches(LaunchServerAgentCommand request, ServerAgentPreparationAttempt attempt,
        ServerAgentBinding binding, ServerAgentCredential credential, CancellationToken cancellationToken) =>
        attempt.SshUser == "db-pitr-agent" &&
        await agentContext.ServerAgentPreparationAttempts.AsNoTracking().AnyAsync(x => x.Id == attempt.Id &&
            x.CompanyId == request.CompanyId && x.ServerId == request.ServerId && x.BindingId == request.BindingId &&
            x.RequestedByUserId == request.UserId && x.IsActive && x.State == attempt.State && x.Revision == attempt.Revision, cancellationToken) &&
        await context.Servers.AsNoTracking().AnyAsync(x => x.Id == attempt.ServerId && x.CompanyId == request.CompanyId && x.IsActive &&
            x.Host == attempt.Host && x.SshPort == attempt.SshPort && x.SshUser == attempt.SshUser &&
            x.SshKeySecretId == attempt.SshKeySecretId && x.HostKeyFingerprint == attempt.ExpectedFingerprint, cancellationToken) &&
        await agentContext.ServerAgentBindings.AsNoTracking().AnyAsync(x => x.Id == binding.Id && x.CompanyId == request.CompanyId &&
            x.ServerId == attempt.ServerId && x.IsActive && x.State == "pending" && x.Revision == binding.Revision &&
            x.CredentialId == credential.Id && x.AgentInstanceId == binding.AgentInstanceId, cancellationToken) &&
        await agentContext.ServerAgentCredentials.AsNoTracking().AnyAsync(x => x.Id == credential.Id && x.CompanyId == request.CompanyId &&
            x.IsActive && x.EncryptedValue == credential.EncryptedValue, cancellationToken) &&
        await context.Secrets.AsNoTracking().AnyAsync(x => x.Id == attempt.SshKeySecretId && x.CompanyId == request.CompanyId && x.IsActive, cancellationToken) &&
        await bootstrapContext.ServerBootstrapOperations.AsNoTracking().AnyAsync(x => x.CompanyId == request.CompanyId &&
            x.ServerId == attempt.ServerId && x.State == ServerBootstrapState.Completed && x.ServiceKeySecretId == attempt.SshKeySecretId &&
            x.Host == attempt.Host && x.SshPort == attempt.SshPort && x.ExpectedFingerprint == attempt.ExpectedFingerprint, cancellationToken) &&
        !await bootstrapContext.ServerBootstrapOperations.AsNoTracking().AnyAsync(x => x.CompanyId == request.CompanyId &&
            x.ServerId == attempt.ServerId && x.State != ServerBootstrapState.Completed, cancellationToken);

    private static BusinessException Unavailable() => new(LocalizedText.Select(
        "A preparação do agente não está disponível ou os dados do servidor foram alterados.",
        "Agent preparation is unavailable or the server details have changed."), "server.agent_preparation_unavailable");
}
