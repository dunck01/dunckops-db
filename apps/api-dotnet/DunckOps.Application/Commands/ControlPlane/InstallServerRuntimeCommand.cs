using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using System.Text.Json.Serialization;

namespace DunckOps.Application.Commands.ControlPlane;

public sealed record InstallServerRuntimeCommand(Guid CompanyId, Guid UserId, Guid ServerId, Guid BindingId, Guid AttemptId,
    [property: JsonIgnore] string? RootPrivateKey, [property: JsonIgnore] string? RootPassword, bool UseSavedSshAccess = false)
    : IRequest<InstallServerRuntimeResult>, IAuditableCommand
{
    public string ActionName => "server.agent.runtime.install";
    public string EntityType => "ServerAgentPreparationAttempt";
    public Guid? EntityId => AttemptId;
    public object? AuditMetadata => new { ServerId, BindingId, AttemptId, UseSavedSshAccess };
    public object? AuditResultMetadata(object? response) => response is InstallServerRuntimeResult result
        ? new { result.State, result.Code } : null;
    public override string ToString() => nameof(InstallServerRuntimeCommand);
}

public sealed record InstallServerRuntimeResult(string State, string? Code = null);

public sealed class InstallServerRuntimeCommandHandler(IApplicationDbContext context, IServerBootstrapDbContext bootstrapContext,
    IServerAgentDbContext agentContext, IAuthorizationService authorization, IEncryptionService encryption,
    IServerAgentPreparationPreflight preflight, IServerRuntimeInstaller installer, IAgentContainerLauncher keyValidator,
    IAgentAdministrativeAccessProbe accessProbe)
    : IRequestHandler<InstallServerRuntimeCommand, InstallServerRuntimeResult>
{
    public async Task<InstallServerRuntimeResult> Handle(InstallServerRuntimeCommand request, CancellationToken cancellationToken)
    {
        if (!await authorization.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
            throw new ForbiddenException();
        var hasKey = !string.IsNullOrWhiteSpace(request.RootPrivateKey);
        var hasPassword = !string.IsNullOrEmpty(request.RootPassword);
        if (request.CompanyId == Guid.Empty || request.UserId == Guid.Empty || request.ServerId == Guid.Empty ||
            request.BindingId == Guid.Empty || request.AttemptId == Guid.Empty ||
            (request.UseSavedSshAccess ? request.RootPrivateKey != null || request.RootPassword != null : !hasKey || hasPassword) ||
            request.RootPrivateKey?.Length > 32768)
            throw new BusinessException(LocalizedText.Select("A instalação do runtime exige somente a chave root.",
                "Runtime installation requires only the root key."), "server.runtime_invalid_access");

        if (hasKey && !keyValidator.IsValidPrivateKey(request.RootPrivateKey!))
            throw new BusinessException(LocalizedText.Select(
                "A chave privada administrativa é inválida ou não é suportada.",
                "The administrative private key is invalid or unsupported."), "server.agent_invalid_private_key");

        var attempt = await agentContext.ServerAgentPreparationAttempts.SingleOrDefaultAsync(x =>
            x.Id == request.AttemptId && x.CompanyId == request.CompanyId && x.ServerId == request.ServerId &&
            x.BindingId == request.BindingId && x.IsActive, cancellationToken)
            ?? throw Unavailable();
        if (attempt.State is "runtime_installing" or "reconciliation_required")
            return new InstallServerRuntimeResult(attempt.State, "server.runtime_reconciliation_required");
        if (attempt.State != "reserved" || attempt.RequestedByUserId != request.UserId) throw Unavailable();
        await ServerBootstrapGuard.EnsureResolvedAsync(bootstrapContext, request.CompanyId, request.ServerId, cancellationToken);
        if (!await MatchesSnapshot(request, attempt, cancellationToken)) throw Unavailable();

        var secret = await context.Secrets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == attempt.SshKeySecretId &&
            x.CompanyId == request.CompanyId && x.IsActive, cancellationToken) ?? throw Unavailable();
        var observed = await preflight.InspectAsync(attempt.Host, attempt.SshPort, attempt.SshUser,
            encryption.Decrypt(secret.EncryptedValue), attempt.ExpectedFingerprint, cancellationToken);
        if (observed == AgentDockerPreflightStatus.DockerReady)
            return new InstallServerRuntimeResult(attempt.State, "server.runtime_already_ready");
        if (observed != AgentDockerPreflightStatus.DockerMissing)
            throw new BusinessException(LocalizedText.Select(
                "O runtime não pode ser instalado neste estado. Inspecione de novo antes de continuar.",
                "The runtime cannot be installed in this state. Inspect again before continuing."),
                "server.runtime_not_missing");

        var savedAccess = request.UseSavedSshAccess
            ? await ServerAgentSavedAccessResolver.RequireReadyAsync(context, bootstrapContext, agentContext, encryption, accessProbe,
                request.CompanyId, request.UserId, request.ServerId, request.BindingId, request.AttemptId, cancellationToken)
            : null;
        if (savedAccess != null && (!savedAccess.Matches(attempt) ||
            !await savedAccess.SecretStillMatchesAsync(context, request.CompanyId, cancellationToken))) throw Unavailable();
        if (savedAccess == null) await ServerAgentSavedAccessResolver.RequireTemporaryRootAsync(accessProbe, attempt.Host, attempt.SshPort,
            request.RootPrivateKey, request.RootPassword, attempt.ExpectedFingerprint, cancellationToken);
        // Revalidate after the read-only SSH probe, before committing dispatch intent.
        if (!await MatchesSnapshot(request, attempt, cancellationToken)) throw Unavailable();
        attempt.MarkRuntimeInstalling();
        await agentContext.SaveChangesAsync(cancellationToken);

        var outcome = await installer.InstallDockerRuntimeAsync(attempt.Host, attempt.SshPort, savedAccess?.PrivateKey ?? request.RootPrivateKey!,
            attempt.ExpectedFingerprint, cancellationToken, savedAccess?.Execution, bindingId: request.BindingId,
            agentId: (await agentContext.ServerAgentBindings.AsNoTracking().SingleAsync(x => x.Id == request.BindingId && x.CompanyId == request.CompanyId, cancellationToken)).AgentInstanceId,
            attemptId: attempt.Id);
        if (savedAccess != null && !await savedAccess.SecretStillMatchesAsync(context, request.CompanyId, cancellationToken) ||
            !await SnapshotStillMatches(request, attempt, cancellationToken))
        {
            attempt.RequireReconciliation();
            await agentContext.SaveChangesAsync(CancellationToken.None);
            return new InstallServerRuntimeResult(attempt.State, "server.runtime_reconciliation_required");
        }

        if (outcome == ServerRuntimeInstallOutcome.Installed)
        {
            attempt.ReleaseRuntimeInstall();
            await agentContext.SaveChangesAsync(CancellationToken.None);
            return new InstallServerRuntimeResult(attempt.State, "server.runtime_installed");
        }
        if (outcome == ServerRuntimeInstallOutcome.Unsupported)
        {
            attempt.ReleaseRuntimeInstall();
            await agentContext.SaveChangesAsync(CancellationToken.None);
            return new InstallServerRuntimeResult(attempt.State, "server.runtime_unsupported");
        }

        attempt.RequireReconciliation();
        await agentContext.SaveChangesAsync(CancellationToken.None);
        return new InstallServerRuntimeResult(attempt.State, "server.runtime_reconciliation_required");
    }

    private async Task<bool> SnapshotStillMatches(InstallServerRuntimeCommand request,
        DunckOps.Domain.Entities.ServerAgentPreparationAttempt attempt, CancellationToken cancellationToken) =>
        await agentContext.ServerAgentPreparationAttempts.AsNoTracking().AnyAsync(x => x.Id == attempt.Id &&
            x.CompanyId == request.CompanyId && x.State == "runtime_installing" && x.Revision == attempt.Revision, cancellationToken) &&
        await MatchesSnapshot(request, attempt, cancellationToken);

    private async Task<bool> MatchesSnapshot(InstallServerRuntimeCommand request,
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
