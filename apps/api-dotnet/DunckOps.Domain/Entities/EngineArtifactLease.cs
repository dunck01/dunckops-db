namespace DunckOps.Domain.Entities;

public sealed class EngineArtifactLease : Entity
{
    public Guid CompanyId { get; set; }
    public Guid SnapshotCatalogId { get; set; }
    public Guid? ExecutionId { get; set; }
    public Guid? ActorId { get; set; }
    public string Kind { get; set; } = string.Empty;
    public DateTime? ReleasedAtUtc { get; set; }
}
