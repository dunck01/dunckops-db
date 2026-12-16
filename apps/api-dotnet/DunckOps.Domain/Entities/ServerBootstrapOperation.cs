using DunckOps.Domain.Enums;

namespace DunckOps.Domain.Entities;

// This operation identifies one server bootstrap, not an agent or database job.
public sealed class ServerBootstrapOperation : Entity
{
    public Guid CompanyId { get; private set; }
    public Guid ServerId { get; private set; }
    public Guid RequestedByUserId { get; private set; }
    public Guid ServiceKeySecretId { get; private set; }
    public string Host { get; private set; } = string.Empty;
    public int SshPort { get; private set; }
    public string ExpectedFingerprint { get; private set; } = string.Empty;
    public ServerBootstrapState State { get; private set; }
    public Guid? AttemptId { get; private set; }
    // Tied to one attempt so an older panel cannot accidentally inherit this capability.
    public Guid? GuardedAttemptId { get; private set; }
    public DateTime? AttemptStartedAtUtc { get; private set; }
    public DateTime? CompletedAtUtc { get; private set; }
    public long Revision { get; private set; }

    private ServerBootstrapOperation() { }

    public static ServerBootstrapOperation Reserve(Guid companyId, Guid serverId, Guid userId, Guid secretId,
        string host, int sshPort, string expectedFingerprint, Guid operationId)
    {
        if (companyId == Guid.Empty || serverId == Guid.Empty || userId == Guid.Empty || secretId == Guid.Empty || operationId == Guid.Empty ||
            string.IsNullOrWhiteSpace(host) || host.Length > 255 || sshPort is < 1 or > 65535 ||
            string.IsNullOrWhiteSpace(expectedFingerprint) || expectedFingerprint.Length > 64)
            throw new ArgumentException("Invalid bootstrap reservation.");

        return new ServerBootstrapOperation
        {
            Id = operationId,
            CompanyId = companyId,
            ServerId = serverId,
            RequestedByUserId = userId,
            ServiceKeySecretId = secretId,
            Host = host,
            SshPort = sshPort,
            ExpectedFingerprint = expectedFingerprint,
            State = ServerBootstrapState.Reserved
        };
    }

    public void StartAttempt(Guid attemptId)
    {
        if (State != ServerBootstrapState.Reserved || attemptId == Guid.Empty)
            throw new InvalidOperationException("Bootstrap cannot be started in its current state.");
        AttemptId = attemptId;
        GuardedAttemptId = attemptId;
        AttemptStartedAtUtc = DateTime.UtcNow;
        ChangeState(ServerBootstrapState.Executing);
    }

    public void StartVerification(Guid attemptId)
    {
        RequireAttempt(attemptId, ServerBootstrapState.Executing);
        ChangeState(ServerBootstrapState.Verifying);
    }

    public void Complete(Guid attemptId)
    {
        RequireAttempt(attemptId, ServerBootstrapState.Verifying);
        CompletedAtUtc = DateTime.UtcNow;
        ChangeState(ServerBootstrapState.Completed);
    }

    public void CompleteAfterReconciliation(Guid attemptId)
    {
        if (attemptId == Guid.Empty || AttemptId != attemptId ||
            State is not (ServerBootstrapState.Executing or ServerBootstrapState.Verifying or
                ServerBootstrapState.OutcomeUnknown or ServerBootstrapState.ReconciliationRequired))
            throw new InvalidOperationException("Bootstrap attempt does not match.");
        CompletedAtUtc = DateTime.UtcNow;
        ChangeState(ServerBootstrapState.Completed);
    }

    public void MarkOutcomeUnknown(Guid attemptId)
    {
        if (AttemptId != attemptId || attemptId == Guid.Empty ||
            State is not (ServerBootstrapState.Executing or ServerBootstrapState.Verifying))
            throw new InvalidOperationException("Bootstrap attempt does not match.");
        ChangeState(ServerBootstrapState.OutcomeUnknown);
    }

    public void MarkNotStarted(Guid attemptId)
    {
        RequireAttempt(attemptId, ServerBootstrapState.Executing);
        ChangeState(ServerBootstrapState.Reserved);
    }

    public void RearmAfterFencing(Guid attemptId)
    {
        if (attemptId == Guid.Empty || AttemptId != attemptId || GuardedAttemptId != attemptId ||
            State is not (ServerBootstrapState.Executing or ServerBootstrapState.Verifying or
                ServerBootstrapState.OutcomeUnknown or ServerBootstrapState.ReconciliationRequired))
            throw new InvalidOperationException("Bootstrap attempt cannot be rearmed.");
        ChangeState(ServerBootstrapState.Reserved);
    }

    public void RequireReconciliation()
    {
        if (State is not (ServerBootstrapState.Executing or ServerBootstrapState.Verifying or ServerBootstrapState.OutcomeUnknown))
            throw new InvalidOperationException("Bootstrap does not require reconciliation.");
        ChangeState(ServerBootstrapState.ReconciliationRequired);
    }

    private void RequireAttempt(Guid attemptId, ServerBootstrapState expectedState)
    {
        if (attemptId == Guid.Empty || AttemptId != attemptId || State != expectedState)
            throw new InvalidOperationException("Bootstrap attempt does not match.");
    }

    private void ChangeState(ServerBootstrapState state)
    {
        State = state;
        Revision = checked(Revision + 1);
        MarkAsUpdated();
    }
}
