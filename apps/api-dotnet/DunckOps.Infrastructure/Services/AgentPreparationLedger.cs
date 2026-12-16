using DunckOps.Application.Interfaces;

namespace DunckOps.Infrastructure.Services;

public sealed class AgentPreparationLedger : IAgentPreparationLedger
{
    public async Task<AgentPreparationLedgerOutcome> ReconcileLedgerAsync(string host, int port, string? privateKey, string? password,
        string fingerprint, Guid bindingId, Guid agentId, Guid attemptId, DateTime completedAtUtc, DateTime observedAtUtc,
        bool observeOnly, CancellationToken cancellationToken, AgentAdministrativeExecution? execution = null) =>
        await AgentPreparationFenceTransport.ReconcileLedgerAsync(host, port, privateKey, password, fingerprint, bindingId,
            agentId, attemptId, completedAtUtc, observedAtUtc, observeOnly, cancellationToken, execution) switch
        {
            AgentPreparationFenceOutcome.Ready => AgentPreparationLedgerOutcome.Ready,
            AgentPreparationFenceOutcome.Unavailable => AgentPreparationLedgerOutcome.Unavailable,
            AgentPreparationFenceOutcome.Busy => AgentPreparationLedgerOutcome.Busy,
            _ => AgentPreparationLedgerOutcome.Unknown
        };
    public async Task<AgentPreparationLedgerOutcome> RecoverAsync(string host, int port, string? privateKey, string? password,
        string fingerprint, Guid bindingId, Guid agentId, Guid attemptId, Guid nextExecutionId, CancellationToken cancellationToken, AgentAdministrativeExecution? execution = null) =>
        await AgentPreparationFenceTransport.RecoverAsync(host, port, privateKey, password, fingerprint,
            bindingId, agentId, attemptId, nextExecutionId, cancellationToken, execution) == AgentPreparationFenceOutcome.RecoveredUnstarted
            ? AgentPreparationLedgerOutcome.RecoveredUnstarted : AgentPreparationLedgerOutcome.Unknown;
    // Fencing only blocks future dispatch; it does not establish that prior work stopped.
    public async Task<AgentPreparationLedgerOutcome> FenceAsync(string host, int port, string? privateKey, string? password,
        string fingerprint, Guid bindingId, Guid agentId, Guid attemptId, CancellationToken cancellationToken) =>
        await AgentPreparationFenceTransport.FenceAsync(host, port, privateKey, password, fingerprint,
            bindingId, agentId, attemptId, cancellationToken) switch
        {
            AgentPreparationFenceOutcome.FencedUnverified => AgentPreparationLedgerOutcome.FencedUnverified,
            AgentPreparationFenceOutcome.Busy => AgentPreparationLedgerOutcome.Busy,
            AgentPreparationFenceOutcome.Unavailable => AgentPreparationLedgerOutcome.Unavailable,
            _ => AgentPreparationLedgerOutcome.Unknown
        };

    public async Task<AgentPreparationLedgerOutcome> InitializeAsync(string host, int port, string? privateKey, string? password,
        string fingerprint, Guid bindingId, Guid agentId, CancellationToken cancellationToken, AgentAdministrativeExecution? execution = null) =>
        await AgentPreparationFenceTransport.InitializeAsync(host, port, privateKey, password, fingerprint,
            bindingId, agentId, cancellationToken, execution) switch
        {
            AgentPreparationFenceOutcome.Ready => AgentPreparationLedgerOutcome.Ready,
            AgentPreparationFenceOutcome.Busy => AgentPreparationLedgerOutcome.Busy,
            AgentPreparationFenceOutcome.OwnershipConflict => AgentPreparationLedgerOutcome.OwnershipConflict,
            AgentPreparationFenceOutcome.Unavailable => AgentPreparationLedgerOutcome.Unavailable,
            _ => AgentPreparationLedgerOutcome.Unknown
        };
}
