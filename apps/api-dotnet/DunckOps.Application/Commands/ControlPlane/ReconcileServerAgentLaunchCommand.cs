using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

public sealed record ReconcileServerAgentLaunchCommand(Guid CompanyId, Guid UserId, Guid ServerId, Guid BindingId,
    Guid AttemptId, [property: JsonIgnore] string? RootPrivateKey, [property: JsonIgnore] string? RootPassword, bool UseSavedSshAccess = false)
    : IRequest<LaunchServerAgentResult>, IAuditableCommand
{
    public string ActionName => "server.agent.launch.reconcile";
    public string EntityType => "ServerAgentPreparationAttempt";
    public Guid? EntityId => AttemptId;
    public object? AuditMetadata => new { ServerId, BindingId, AttemptId, UseSavedSshAccess };
    public object? AuditResultMetadata(object? response) => response is LaunchServerAgentResult result ? new { result.State } : null;
    public override string ToString() => nameof(ReconcileServerAgentLaunchCommand);
}

public sealed class ReconcileServerAgentLaunchCommandHandler(IApplicationDbContext context,
    IServerBootstrapDbContext bootstrapContext, IServerAgentDbContext agents, IAuthorizationService authorization,
    IAgentContainerLauncher launcher, IAgentPreparationLedger ledger, IEncryptionService encryption, IAgentAdministrativeAccessProbe accessProbe)
    : IRequestHandler<ReconcileServerAgentLaunchCommand, LaunchServerAgentResult>
{
    public async Task<LaunchServerAgentResult> Handle(ReconcileServerAgentLaunchCommand request, CancellationToken cancellationToken)
    {
        if (!await authorization.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
            throw new ForbiddenException();
        if (request.CompanyId == Guid.Empty || request.UserId == Guid.Empty || request.ServerId == Guid.Empty ||
            request.BindingId == Guid.Empty || request.AttemptId == Guid.Empty ||
            (request.UseSavedSshAccess ? request.RootPrivateKey != null || request.RootPassword != null :
                string.IsNullOrWhiteSpace(request.RootPrivateKey) || request.RootPrivateKey.Length > 32768 ||
                !string.IsNullOrEmpty(request.RootPassword) || !launcher.IsValidPrivateKey(request.RootPrivateKey)))
            throw new BusinessException(LocalizedText.Select("A chave privada administrativa é inválida ou não é suportada.",
                "The administrative private key is invalid or unsupported."), "server.agent_invalid_private_key");

        var attempt = await agents.ServerAgentPreparationAttempts.SingleOrDefaultAsync(x => x.Id == request.AttemptId &&
            x.CompanyId == request.CompanyId && x.ServerId == request.ServerId && x.BindingId == request.BindingId && x.IsActive,
            cancellationToken) ?? throw Unavailable();
        if (attempt.RequestedByUserId != request.UserId) throw new ForbiddenException();
        if (attempt.State != "reconciliation_required") return new(attempt.State);
        var binding = await agents.ServerAgentBindings.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.BindingId &&
            x.CompanyId == request.CompanyId && x.ServerId == request.ServerId && x.IsActive && x.State == "pending",
            cancellationToken) ?? throw Unavailable();
        var credential = await agents.ServerAgentCredentials.AsNoTracking().SingleOrDefaultAsync(x => x.Id == binding.CredentialId &&
            x.CompanyId == request.CompanyId && x.IsActive, cancellationToken) ?? throw Unavailable();
        var snapshot = new LaunchServerAgentCommand(request.CompanyId, request.UserId, request.ServerId, request.BindingId,
            request.AttemptId, null, null);
        var guard = new LaunchServerAgentCommandHandler(context, bootstrapContext, agents, authorization, launcher, encryption, accessProbe);
        if (!await guard.SnapshotMatches(snapshot, attempt, binding, credential, cancellationToken)) throw Unavailable();
        var review = await ServerAgentReviewResolver.LoadAsync(context, request.CompanyId, request.UserId, binding, attempt, cancellationToken);
        if (!review.CanReviewLaunchRecovery) throw Unavailable();
        var savedAccess = request.UseSavedSshAccess
            ? await ServerAgentSavedAccessResolver.RequireReadyAsync(context, bootstrapContext, agents, encryption, accessProbe,
                request.CompanyId, request.UserId, request.ServerId, request.BindingId, request.AttemptId, cancellationToken, allowReconciliation: true)
            : null;
        if (savedAccess != null && (!savedAccess.Matches(attempt) ||
            !await savedAccess.SecretStillMatchesAsync(context, request.CompanyId, cancellationToken))) throw Unavailable();
        if (!await guard.SnapshotMatches(snapshot, attempt, binding, credential, cancellationToken)) throw Unavailable();

        // Stable per revision: explicit recovery replays use the same remote successor.
        // No automatic retry. The current execution remains blocked by reconciliation_required.
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"agent-launch-recovery-v1:{attempt.Id:D}:{attempt.Revision}"));
        var next = new Guid(bytes.AsSpan(0, 16));
        var outcome = await ledger.RecoverAsync(attempt.Host, attempt.SshPort, savedAccess?.PrivateKey ?? request.RootPrivateKey, null,
            attempt.ExpectedFingerprint, binding.Id, binding.AgentInstanceId, attempt.LaunchExecutionId ?? attempt.Id, next,
            cancellationToken, savedAccess?.Execution);
        if (outcome != AgentPreparationLedgerOutcome.RecoveredUnstarted ||
            savedAccess != null && !await savedAccess.SecretStillMatchesAsync(context, request.CompanyId, cancellationToken) ||
            !await guard.SnapshotMatches(snapshot, attempt, binding, credential, cancellationToken))
            return new(attempt.State, "server.agent_recovery_not_confirmed");
        attempt.ReconcileUnstartedLaunch(next);
        try { await agents.SaveChangesAsync(CancellationToken.None); }
        catch { agents.DetachAttempt(attempt); throw; }
        return new(attempt.State);
    }

    private static BusinessException Unavailable() => new(LocalizedText.Select(
        "A preparação do agente não está disponível ou os dados do servidor foram alterados.",
        "Agent preparation is unavailable or the server details have changed."), "server.agent_preparation_unavailable");
}
