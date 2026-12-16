namespace DunckOps.Domain.Entities;

// Catalog foundation only. A pending binding is not proof of an agent or permission to route.
public sealed class ServerAgentBinding : Entity
{
    public Guid CompanyId { get; private set; }
    public Guid ServerId { get; private set; }
    public Guid AgentInstanceId { get; private set; }
    public Guid CredentialId { get; private set; }
    public string State { get; private set; } = "pending";
    public long Revision { get; private set; }
    public string? VerifiedTransportHost { get; private set; }
    public int? VerifiedTransportPort { get; private set; }
    public long TransportRevision { get; private set; }
    public Guid? SuspensionOperationId { get; private set; }

    public void SuspendDispatch(Guid operationId)
    {
        if (State != "active" || operationId == Guid.Empty) throw new InvalidOperationException("Binding cannot be suspended.");
        SuspensionOperationId = operationId;
        ChangeState("reconciliation_required");
    }
    public void ResumeVerifiedDispatch()
    {
        if (State != "reconciliation_required" || SuspensionOperationId == null) throw new InvalidOperationException("Binding was not explicitly suspended.");
        SuspensionOperationId = null;
        ChangeState("active");
    }
    public void RevokeDispatch()
    {
        if (State != "active" && !(State == "reconciliation_required" && SuspensionOperationId != null))
            throw new InvalidOperationException("Binding cannot be revoked without reconciliation.");
        SuspensionOperationId = null;
        ChangeState("revoked");
    }

    // Transport relocation keeps agent identity and operation binding revision unchanged.
    // Historical bootstrap/preparation snapshots are never rewritten.
    public void RelocateVerifiedTransport(string host, int port)
    {
        if (State != "active" || string.IsNullOrWhiteSpace(host) || host.Length > 255 ||
            host != host.Trim() || host.Any(char.IsControl) || port is < 1 or > 65535)
            throw new InvalidOperationException("Invalid verified agent transport.");
        VerifiedTransportHost = host;
        VerifiedTransportPort = port;
        TransportRevision = checked(TransportRevision + 1);
        MarkAsUpdated();
    }

    private ServerAgentBinding() { }

    public static ServerAgentBinding Reserve(Guid companyId, Guid serverId, Guid agentInstanceId, Guid credentialId, Guid operationId)
    {
        if (companyId == Guid.Empty || serverId == Guid.Empty || agentInstanceId == Guid.Empty || credentialId == Guid.Empty || operationId == Guid.Empty)
            throw new ArgumentException("Invalid agent binding reservation.");

        return new ServerAgentBinding
        {
            Id = operationId,
            CompanyId = companyId,
            ServerId = serverId,
            AgentInstanceId = agentInstanceId,
            CredentialId = credentialId
        };
    }

    public void Activate()
    {
        if (State != "pending") throw new InvalidOperationException("Agent binding cannot be activated.");
        ChangeState("active");
    }

    public void ConfirmObservedPreparationIdentity()
    {
        if (State is not ("pending" or "reconciliation_required") || SuspensionOperationId != null)
            throw new InvalidOperationException("Preparation identity cannot activate this binding.");
        ChangeState("active");
    }

    public void RequireReconciliation()
    {
        if (State is not ("pending" or "active")) throw new InvalidOperationException("Agent binding cannot be reconciled.");
        ChangeState("reconciliation_required");
    }

    private void ChangeState(string state)
    {
        State = state;
        Revision = checked(Revision + 1);
        MarkAsUpdated();
    }
}
