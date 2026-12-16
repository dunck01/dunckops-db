using System.Text.Json;
using System.Text.Json.Serialization;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

public sealed record ReconcileServerAgentLedgerCommand(Guid CompanyId, Guid UserId, Guid ServerId, Guid BindingId,
    Guid AttemptId, [property: JsonIgnore] string? RootPrivateKey, [property: JsonIgnore] string? RootPassword,
    bool UseSavedSshAccess = false, bool ObserveOnly = false) : IRequest<ReconcileServerAgentLedgerResult>, IAuditableCommand
{
    public string ActionName => ObserveOnly ? "server.agent.ledger.confirm" : "server.agent.ledger.reconcile";
    public string EntityType => "ServerAgentPreparationAttempt";
    public Guid? EntityId => AttemptId;
    public object AuditMetadata => new { ServerId, BindingId, AttemptId, UseSavedSshAccess, ObserveOnly };
    public object? AuditResultMetadata(object? response) => response is ReconcileServerAgentLedgerResult result
        ? new { result.State, result.Code } : null;
    public override string ToString() => nameof(ReconcileServerAgentLedgerCommand);
}

public sealed record ReconcileServerAgentLedgerResult(string State, string? Code = null);

public sealed class ReconcileServerAgentLedgerCommandHandler(IApplicationDbContext context,
    IServerBootstrapDbContext bootstrap, IServerAgentDbContext agents, IAuthorizationService authorization,
    IEncryptionService encryption, IAgentAdministrativeAccessProbe accessProbe, IAgentPreparationLedger ledger,
    IAgentContainerLauncher keyValidator) : IRequestHandler<ReconcileServerAgentLedgerCommand, ReconcileServerAgentLedgerResult>
{
    public async Task<ReconcileServerAgentLedgerResult> Handle(ReconcileServerAgentLedgerCommand request, CancellationToken ct)
    {
        if (!await authorization.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", ct)) throw new ForbiddenException();
        var hasKey = !string.IsNullOrWhiteSpace(request.RootPrivateKey);
        var hasPassword = !string.IsNullOrEmpty(request.RootPassword);
        if (request.ServerId == Guid.Empty || request.BindingId == Guid.Empty || request.AttemptId == Guid.Empty ||
            (request.UseSavedSshAccess ? request.RootPrivateKey != null || request.RootPassword != null : hasKey == hasPassword) ||
            request.RootPrivateKey?.Length > 32768 || request.RootPassword?.Length > 500 ||
            hasKey && !keyValidator.IsValidPrivateKey(request.RootPrivateKey!)) throw Unavailable();
        var attempt = await agents.ServerAgentPreparationAttempts.SingleOrDefaultAsync(x => x.Id == request.AttemptId &&
            x.CompanyId == request.CompanyId && x.ServerId == request.ServerId && x.BindingId == request.BindingId && x.IsActive, ct)
            ?? throw Unavailable();
        if (attempt.RequestedByUserId != request.UserId) throw new ForbiddenException();
        if (attempt.State == "ledger_ready") return new(attempt.State);
        if (attempt.State is not ("reconciliation_required" or "dispatching")) throw Unavailable();
        var binding = await agents.ServerAgentBindings.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.BindingId &&
            x.CompanyId == request.CompanyId && x.ServerId == request.ServerId && x.IsActive && x.State == "pending", ct) ?? throw Unavailable();
        var review = await ServerAgentReviewResolver.LoadAsync(context, request.CompanyId, request.UserId, binding, attempt, ct);
        if (request.ObserveOnly ? !review.CanConfirmPreparation : !review.CanReviewPreparation) throw Unavailable();
        // Loading validates bootstrap, host fingerprint, service key and tenant ownership even for explicit root access.
        var registered = await ServerAgentSavedAccessResolver.LoadAsync(context, bootstrap, agents, encryption,
            request.CompanyId, request.UserId, request.ServerId, request.BindingId, request.AttemptId, ct, allowReconciliation: true);
        if (!registered.Matches(attempt)) throw Unavailable();
        var saved = request.UseSavedSshAccess ? registered : null;
        var privateKey = saved?.PrivateKey ?? request.RootPrivateKey;
        var execution = saved?.Execution;
        var permission = await accessProbe.CheckAsync(attempt.Host, attempt.SshPort, execution?.User ?? "root", privateKey,
            attempt.ExpectedFingerprint, ct, request.RootPassword);
        if (permission != AgentAdministrativeAccessStatus.Ready)
            throw new BusinessException(LocalizedText.Select(
                "O acesso administrativo não foi confirmado. Confira a credencial e as permissões; nenhuma preparação foi enviada.",
                "Administrative access was not confirmed. Check the credential and permissions; no preparation was dispatched."),
                "server.agent_administrative_access_unconfirmed");
        var completedAt = request.ObserveOnly ? DateTime.UtcNow : await FindTerminalReceipt(request, attempt, ct);
        if (completedAt == null)
            throw new BusinessException(LocalizedText.Select(
                "Não há confirmação suficiente de término da execução anterior para concluir uma preparação ausente. Use a conferência sem alterações e preserve a tentativa.",
                "There is insufficient confirmation that the previous execution ended to complete missing preparation. Use the read-only check and preserve the attempt."),
                "server.agent_ledger_terminal_unverified");
        if (!await Matches(request, attempt, binding, registered, ct)) throw Unavailable();
        if (!request.ObserveOnly)
        {
            // Persist one dispatch on this same attempt. Unknown results remain dispatching;
            // they can only be observed, never dispatched again under another name or ID.
            attempt.MarkLedgerReviewDispatching();
            try { await agents.SaveChangesAsync(ct); }
            catch { agents.DetachAttempt(attempt); throw; }
        }
        try
        {
            if (!await Matches(request, attempt, binding, registered, ct)) throw Unavailable();
            var outcome = await ledger.ReconcileLedgerAsync(attempt.Host, attempt.SshPort, privateKey, request.RootPassword,
                attempt.ExpectedFingerprint, binding.Id, binding.AgentInstanceId, attempt.Id, completedAt.Value, DateTime.UtcNow,
                request.ObserveOnly, ct, execution);
            if (outcome != AgentPreparationLedgerOutcome.Ready || !await Matches(request, attempt, binding, registered, ct))
                return new(attempt.State, "server.agent_ledger_not_confirmed");
            attempt.ConfirmReconciledLedger();
            try { await agents.SaveChangesAsync(CancellationToken.None); }
            catch { agents.DetachAttempt(attempt); throw; }
            return new(attempt.State, "server.agent_ledger_confirmed");
        }
        catch
        {
            agents.DetachAttempt(attempt);
            throw;
        }
    }

    private async Task<DateTime?> FindTerminalReceipt(ReconcileServerAgentLedgerCommand request, ServerAgentPreparationAttempt attempt, CancellationToken ct)
    {
        if (attempt.DispatchStartedAtUtc == null) return null;
        var entries = await context.AuditLogs.AsNoTracking().Where(x => x.CompanyId == request.CompanyId && x.UserId == request.UserId &&
            x.EntityType == "ServerAgentPreparationAttempt" && x.EntityId == attempt.Id && x.Action == "server.agent.ledger.initialize" &&
            x.CreatedAt >= attempt.DispatchStartedAtUtc).OrderBy(x => x.CreatedAt).Select(x => new { x.CreatedAt, x.Metadata }).Take(64).ToListAsync(ct);
        foreach (var entry in entries)
        {
            if (entry.Metadata is null || entry.Metadata.Length > 16384) continue;
            try
            {
                using var doc = JsonDocument.Parse(entry.Metadata, new JsonDocumentOptions { MaxDepth = 8 });
                var root = doc.RootElement;
                if (root.GetProperty("outcome").GetString() != "succeeded" || root.GetProperty("result").GetProperty("State").GetString() != "reconciliation_required") continue;
                var data = root.GetProperty("request");
                if (data.GetProperty("ServerId").GetGuid() == request.ServerId && data.GetProperty("BindingId").GetGuid() == request.BindingId &&
                    data.GetProperty("AttemptId").GetGuid() == request.AttemptId && entry.CreatedAt.Kind == DateTimeKind.Utc) return entry.CreatedAt;
            }
            catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { }
        }
        return null;
    }

    private async Task<bool> Matches(ReconcileServerAgentLedgerCommand request, ServerAgentPreparationAttempt attempt,
        ServerAgentBinding binding, ServerAgentSavedAccess access, CancellationToken ct) => access.Matches(attempt) &&
        await access.SecretStillMatchesAsync(context, request.CompanyId, ct) &&
        await agents.ServerAgentPreparationAttempts.AsNoTracking().AnyAsync(x => x.Id == attempt.Id && x.CompanyId == request.CompanyId &&
            x.ServerId == request.ServerId && x.BindingId == binding.Id && x.RequestedByUserId == request.UserId && x.IsActive &&
            x.State == attempt.State && x.Revision == attempt.Revision, ct) &&
        await agents.ServerAgentBindings.AsNoTracking().AnyAsync(x => x.Id == binding.Id && x.CompanyId == request.CompanyId &&
            x.ServerId == request.ServerId && x.IsActive && x.State == "pending" && x.Revision == binding.Revision &&
            x.AgentInstanceId == binding.AgentInstanceId && x.CredentialId == binding.CredentialId, ct) &&
        await context.Servers.AsNoTracking().AnyAsync(x => x.Id == request.ServerId && x.CompanyId == request.CompanyId && x.IsActive &&
            x.Host == attempt.Host && x.SshPort == attempt.SshPort && x.SshUser == attempt.SshUser &&
            x.SshKeySecretId == attempt.SshKeySecretId && x.HostKeyFingerprint == attempt.ExpectedFingerprint, ct) &&
        await bootstrap.ServerBootstrapOperations.AsNoTracking().AnyAsync(x => x.CompanyId == request.CompanyId && x.ServerId == request.ServerId &&
            x.State == DunckOps.Domain.Enums.ServerBootstrapState.Completed && x.ServiceKeySecretId == attempt.SshKeySecretId &&
            x.Host == attempt.Host && x.SshPort == attempt.SshPort && x.ExpectedFingerprint == attempt.ExpectedFingerprint, ct) &&
        !await bootstrap.ServerBootstrapOperations.AsNoTracking().AnyAsync(x => x.CompanyId == request.CompanyId && x.ServerId == request.ServerId &&
            x.State != DunckOps.Domain.Enums.ServerBootstrapState.Completed, ct);

    private static BusinessException Unavailable() => new(LocalizedText.Select(
        "A conferência da preparação não está disponível neste estado ou os dados do servidor foram alterados.",
        "Preparation review is unavailable in this state or the server details have changed."), "server.agent_ledger_review_unavailable");
}
