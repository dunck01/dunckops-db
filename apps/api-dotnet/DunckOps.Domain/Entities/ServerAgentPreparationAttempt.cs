using System.Text.RegularExpressions;

namespace DunckOps.Domain.Entities;

// A dispatching attempt must never be retried without a future, evidence-based recovery protocol.
public sealed class ServerAgentPreparationAttempt : Entity
{
    public Guid CompanyId { get; private set; }
    public Guid ServerId { get; private set; }
    public Guid BindingId { get; private set; }
    public Guid RequestedByUserId { get; private set; }
    public Guid SshKeySecretId { get; private set; }
    public string Host { get; private set; } = string.Empty;
    public int SshPort { get; private set; }
    public string SshUser { get; private set; } = string.Empty;
    public string ExpectedFingerprint { get; private set; } = string.Empty;
    public string State { get; private set; } = "reserved";
    public long Revision { get; private set; }
    public DateTime? DispatchStartedAtUtc { get; private set; }
    public Guid? LaunchExecutionId { get; private set; }

    // The old execution stays permanently fenced. Only a fresh execution may launch.
    public void ReconcileUnstartedLaunch(Guid executionId)
    {
        if (State != "reconciliation_required" || executionId == Guid.Empty || executionId == (LaunchExecutionId ?? Id))
            throw new InvalidOperationException("Agent launch recovery is unavailable.");
        LaunchExecutionId = executionId;
        ChangeState("credential_staged");
    }

    private ServerAgentPreparationAttempt() { }

    public static ServerAgentPreparationAttempt Reserve(Guid attemptId, Guid companyId, Guid serverId, Guid bindingId,
        Guid userId, Guid sshKeySecretId, string host, int sshPort, string sshUser, string expectedFingerprint)
    {
        if (attemptId == Guid.Empty || companyId == Guid.Empty || serverId == Guid.Empty || bindingId == Guid.Empty ||
            userId == Guid.Empty || sshKeySecretId == Guid.Empty || string.IsNullOrWhiteSpace(host) || host.Length > 255 ||
            host != host.Trim() || host.Any(char.IsControl) || sshPort is < 1 or > 65535 ||
            string.IsNullOrWhiteSpace(sshUser) || sshUser.Length > 128 || sshUser.Any(char.IsControl) ||
            expectedFingerprint is null || !Regex.IsMatch(expectedFingerprint, @"\ASHA256:[A-Za-z0-9+/]{43}\z", RegexOptions.CultureInvariant))
            throw new ArgumentException("Invalid agent preparation reservation.");

        return new ServerAgentPreparationAttempt
        {
            Id = attemptId, CompanyId = companyId, ServerId = serverId, BindingId = bindingId,
            RequestedByUserId = userId, SshKeySecretId = sshKeySecretId, Host = host, SshPort = sshPort,
            SshUser = sshUser, ExpectedFingerprint = expectedFingerprint
        };
    }

    public void MarkRuntimeInstalling()
    {
        if (State != "reserved") throw new InvalidOperationException("Server runtime cannot be installed.");
        DispatchStartedAtUtc = DateTime.UtcNow;
        ChangeState("runtime_installing");
    }

    // Only after a definite rejection before apt starts, or after Docker is confirmed ready.
    public void ReleaseRuntimeInstall()
    {
        if (State != "runtime_installing") throw new InvalidOperationException("Server runtime install cannot be released.");
        DispatchStartedAtUtc = null;
        ChangeState("reserved");
    }

    public void MarkDispatching()
    {
        if (State != "reserved") throw new InvalidOperationException("Agent preparation cannot be dispatched.");
        DispatchStartedAtUtc = DateTime.UtcNow;
        ChangeState("dispatching");
    }

    // A separate, explicitly authorized reconciliation of this same attempt.
    // It never returns the attempt to reserved or releases an old fence.
    public void MarkLedgerReviewDispatching()
    {
        if (State != "reconciliation_required") throw new InvalidOperationException("Ledger review is unavailable.");
        ChangeState("dispatching");
    }

    public void ConfirmReconciledLedger()
    {
        if (State is not ("reconciliation_required" or "dispatching")) throw new InvalidOperationException("Ledger confirmation is unavailable.");
        ChangeState("ledger_ready");
    }

    public void RequireReconciliation()
    {
        if (State is not ("dispatching" or "runtime_installing" or "credential_dispatching" or "agent_launching" or "agent_launched"))
            throw new InvalidOperationException("Agent preparation cannot be reconciled.");
        ChangeState("reconciliation_required");
    }

    // Only confirms the remote control ledger, never agent installation or authorization.
    public void MarkLedgerReady()
    {
        if (State != "dispatching") throw new InvalidOperationException("Agent preparation ledger cannot be confirmed.");
        ChangeState("ledger_ready");
    }

    public void MarkCredentialDispatching()
    {
        if (State != "ledger_ready") throw new InvalidOperationException("Agent credential cannot be dispatched.");
        ChangeState("credential_dispatching");
    }

    public void MarkCredentialStaged()
    {
        if (State != "credential_dispatching") throw new InvalidOperationException("Agent credential staging cannot be confirmed.");
        ChangeState("credential_staged");
    }

    public void MarkAgentLaunching()
    {
        if (State != "credential_staged") throw new InvalidOperationException("Agent container launch cannot be dispatched.");
        ChangeState("agent_launching");
    }

    public void MarkAgentLaunched()
    {
        if (State != "agent_launching") throw new InvalidOperationException("Agent container launch cannot be confirmed.");
        ChangeState("agent_launched");
    }

    // Only after a definite pre-start rejection. Never use this when Docker may already have been called.
    public void ReleaseUnstartedLaunch()
    {
        if (State != "agent_launching") throw new InvalidOperationException("Unstarted agent launch cannot be released.");
        ChangeState("credential_staged");
    }

    public void MarkVerified()
    {
        if (State != "agent_launched") throw new InvalidOperationException("Agent preparation verification cannot be confirmed.");
        ChangeState("verified");
    }

    public void ConfirmObservedCredential()
    {
        if (State is not ("credential_dispatching" or "reconciliation_required")) throw new InvalidOperationException("Credential observation unavailable.");
        ChangeState("credential_staged");
    }
    public void ConfirmObservedRuntime()
    {
        if (State is not ("runtime_installing" or "reconciliation_required")) throw new InvalidOperationException("Runtime observation unavailable.");
        DispatchStartedAtUtc = null;
        ChangeState("reserved");
    }
    public void ConfirmObservedIdentity()
    {
        if (State is not ("agent_launched" or "reconciliation_required")) throw new InvalidOperationException("Identity observation unavailable.");
        ChangeState("verified");
    }
    public void ConfirmObservedLaunch()
    {
        if (State is not ("agent_launching" or "reconciliation_required")) throw new InvalidOperationException("Launch observation unavailable.");
        ChangeState("agent_launched");
    }

    private void ChangeState(string state)
    {
        State = state;
        Revision = checked(Revision + 1);
        MarkAsUpdated();
    }
}
