namespace DunckOps.Domain.Entities;

public sealed class EngineActor : Entity
{
    public Guid CompanyId { get; set; }
    public Guid SourceId { get; set; }
    public Guid ActorId { get; set; }
    public string Engine { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public Guid? SnapshotId { get; set; }
    public string? ContainerId { get; set; }
    public string State { get; set; } = "pending";
    public DateTime? LastSeenAtUtc { get; set; }
}
