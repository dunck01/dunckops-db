using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Common.Helpers;

public sealed record ServerAgentReviewDto(string LastRecordedStep, DateTime? LastRecordedAt, bool CanReviewLaunchRecovery,
    bool CanReviewPreparation = false, bool CanConfirmPreparation = false);

public static class ServerAgentReviewResolver
{
    // Audit is navigation context, not proof of remote completion or absence.
    // Never return metadata, error diagnostics or credentials to the browser.
    public static async Task<ServerAgentReviewDto> LoadAsync(IApplicationDbContext context, Guid companyId, Guid userId,
        ServerAgentBinding binding, ServerAgentPreparationAttempt? attempt, CancellationToken ct)
    {
        var attemptId = attempt?.Id;
        var entry = await context.AuditLogs.AsNoTracking().Where(x => x.CompanyId == companyId &&
            ((x.EntityType == "ServerAgentPreparationAttempt" && x.EntityId == attemptId && attemptId != null &&
                (x.Action == "server.agent.ledger.initialize" || x.Action == "server.agent.runtime.install" ||
                 x.Action == "server.agent.credential.stage" || x.Action == "server.agent.container.launch" ||
                 x.Action == "server.agent.ledger.reconcile" || x.Action == "server.agent.ledger.confirm")) ||
             (x.EntityType == "ServerAgentBinding" && x.EntityId == binding.Id && x.Action == "server.agent.binding.activate")))
            .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Select(x => new { x.Action, x.CreatedAt }).FirstOrDefaultAsync(ct);
        var step = entry?.Action switch
        {
            "server.agent.ledger.initialize" or "server.agent.ledger.reconcile" or "server.agent.ledger.confirm" => "prepare_control",
            "server.agent.runtime.install" => "install_runtime",
            "server.agent.credential.stage" => "stage_credential",
            "server.agent.container.launch" => "launch_agent",
            "server.agent.binding.activate" => "verify_identity",
            _ => "unknown"
        };
        var ownPending = binding.State == "pending" && attempt?.RequestedByUserId == userId;
        var ledgerReviewSent = attempt != null && await context.AuditLogs.AsNoTracking().AnyAsync(x =>
            x.CompanyId == companyId && x.EntityId == attempt.Id && x.EntityType == "ServerAgentPreparationAttempt" &&
            x.Action == "server.agent.ledger.reconcile", ct);
        return new(step, entry?.CreatedAt, ownPending && step == "launch_agent" && attempt?.State == "reconciliation_required",
            ownPending && step == "prepare_control" && attempt?.State == "reconciliation_required" && !ledgerReviewSent,
            ownPending && step == "prepare_control" && attempt?.State is "reconciliation_required" or "dispatching");
    }
}
