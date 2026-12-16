namespace DunckOps.Domain.Entities;

// Durable intent and checkpoints only. Administrative credentials must never be stored here.
public sealed class ServerAgentWorkflow : Entity
{
    public Guid CompanyId { get; private set; }
    public Guid ServerId { get; private set; }
    public Guid RequestedByUserId { get; private set; }
    public string Kind { get; private set; } = "";
    public string PlanJson { get; private set; } = "";
    public string PlanHash { get; private set; } = "";
    public string State { get; private set; } = "planned";
    public string Step { get; private set; } = "review";
    public string Code { get; private set; } = "review_required";
    public long Revision { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
    public bool HoldsSlot { get; private set; } = true;
    public bool MaintenanceGateRequired { get; private set; }
    public void RequireMaintenanceGate() { RequireDispatched(); MaintenanceGateRequired = true; }
    public void AwaitMaintenanceContinuation() { RequireDispatched(); Change("uncertain", "maintenance_pending", "maintenance_ready"); }
    public void StartMaintenanceContinuation()
    {
        if (State != "uncertain" || Step != "maintenance_pending") throw new InvalidOperationException("Maintenance continuation is unavailable.");
        Change("running", "maintenance", "executing");
    }
    [System.Text.Json.Serialization.JsonIgnore] public string? CandidateEncryptedValue { get; private set; }
    [System.Text.Json.Serialization.JsonIgnore] public string? PreviousEncryptedValue { get; private set; }

    private ServerAgentWorkflow() { }

    public static ServerAgentWorkflow Plan(Guid company, Guid server, Guid author, string kind, string json, string hash)
    {
        if (company == Guid.Empty || server == Guid.Empty || author == Guid.Empty || json.Length > 16384 || hash.Length != 64 ||
            kind is not ("configure" or "suspend" or "resume" or "revoke" or "rotate_ssh" or "rotate_agent" or "update" or "rollback" or "uninstall")) throw new ArgumentException("Invalid workflow plan.");
        return new() { CompanyId = company, ServerId = server, RequestedByUserId = author, Kind = kind,
            PlanJson = json, PlanHash = hash, ExpiresAtUtc = DateTime.UtcNow.AddMinutes(15) };
    }

    public void AttachEncryptedCandidate(string candidate, string previous)
    {
        if (State != "planned" || CandidateEncryptedValue != null || string.IsNullOrWhiteSpace(candidate) || string.IsNullOrWhiteSpace(previous))
            throw new InvalidOperationException("Invalid credential candidate.");
        CandidateEncryptedValue = candidate; PreviousEncryptedValue = previous;
    }

    public void Start()
    {
        if (State != "planned" || ExpiresAtUtc <= DateTime.UtcNow) throw new InvalidOperationException("Workflow approval expired.");
        Change("running", "preflight", "executing");
    }
    public void Checkpoint(string step)
    {
        if (State != "running") throw new InvalidOperationException("Workflow is not running.");
        Change("running", step, "executing");
    }
    public void Complete() { RequireDispatched(); HoldsSlot = false; Change("completed", "done", "completed"); }
    public void Pause(string code) { RequireDispatched(); Change("uncertain", Step, code); }
    public void AwaitKeyRetirement() { RequireDispatched(); Change("uncertain", "ssh_retire_pending", "candidate_verified_retirement_pending"); }
    public void StartKeyRetirement()
    {
        if (State != "uncertain" || Step != "ssh_retire_pending") throw new InvalidOperationException("Key retirement was not admitted.");
        Change("running", "ssh_retire", "executing");
    }
    // This closes only the coordinator, never releases an uncertain remote attempt or its fences.
    public void CloseObserved(string code) { RequireDispatched(); HoldsSlot = false; Change("paused", Step, code); }
    public void CancelUnstarted()
    {
        if (State != "planned") throw new InvalidOperationException("Only an unstarted plan can be cancelled.");
        HoldsSlot = false; Change("cancelled", "review", "cancelled_before_dispatch");
    }
    private void Change(string state, string step, string code)
    {
        State = state; Step = step; Code = code; Revision = checked(Revision + 1); MarkAsUpdated();
    }
    private void RequireDispatched()
    {
        if (State is not ("running" or "uncertain")) throw new InvalidOperationException("No dispatched workflow to observe.");
    }
}
