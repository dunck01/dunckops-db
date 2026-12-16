namespace DunckOps.Application.Interfaces;

public enum AgentPreparationLedgerOutcome { Unknown, Ready, FencedUnverified, Busy, OwnershipConflict, Unavailable, RecoveredUnstarted }

// Temporary SSH credentials are never included in result objects, logs or audit metadata.
public interface IAgentPreparationLedger
{
    Task<AgentPreparationLedgerOutcome> ReconcileLedgerAsync(string host, int port, string? privateKey, string? password,
        string fingerprint, Guid bindingId, Guid agentId, Guid attemptId, DateTime completedAtUtc, DateTime observedAtUtc,
        bool observeOnly, CancellationToken cancellationToken, AgentAdministrativeExecution? execution = null);
    Task<AgentPreparationLedgerOutcome> RecoverAsync(string host, int port, string? privateKey, string? password,
        string fingerprint, Guid bindingId, Guid agentId, Guid attemptId, Guid nextExecutionId, CancellationToken cancellationToken, AgentAdministrativeExecution? execution = null);
    Task<AgentPreparationLedgerOutcome> InitializeAsync(string host, int port, string? privateKey, string? password,
        string fingerprint, Guid bindingId, Guid agentId, CancellationToken cancellationToken, AgentAdministrativeExecution? execution = null);
    Task<AgentPreparationLedgerOutcome> FenceAsync(string host, int port, string? privateKey, string? password,
        string fingerprint, Guid bindingId, Guid agentId, Guid attemptId, CancellationToken cancellationToken);
}
