using System.Text.Json.Serialization;

namespace DunckOps.Domain.Entities;

public sealed class EngineSnapshotReplica : Entity
{
    public Guid CompanyId { get; set; }
    public Guid SnapshotCatalogId { get; set; }
    public Guid StorageConfigId { get; set; }
    public string ObjectKey { get; set; } = string.Empty;
    public string? ObjectVersionId { get; set; }
    public string State { get; set; } = "pending";
    [JsonIgnore] public string? EncryptedDataKey { get; set; }
    public string? CiphertextSha256 { get; set; }
    public string? PlaintextSha256 { get; set; }
    public long PlaintextBytes { get; set; }
    public long CiphertextBytes { get; set; }
    public DateTime? PublishedAtUtc { get; set; }
    public bool Encrypted { get; set; }
}
