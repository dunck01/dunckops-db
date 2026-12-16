namespace DunckOps.Domain.Entities;

public sealed class EngineSnapshot : Entity
{
    public Guid CompanyId { get; set; }
    public Guid ProjectId { get; set; }
    public Guid SourceId { get; set; }
    public Guid SnapshotId { get; set; }
    public string Engine { get; set; } = string.Empty;
    public string Format { get; set; } = string.Empty;
    public string ManifestSha256 { get; set; } = string.Empty;
    public string ManifestJson { get; set; } = string.Empty;
    public string NativeRelativePath { get; set; } = string.Empty;
    public string State { get; set; } = "pending";
    public long SizeBytes { get; set; }
    public DateTime NativeCreatedAtUtc { get; set; }
    public DateTime? RetentionUntilUtc { get; set; }
    public bool RestoreValidated { get; set; }
}
