namespace DunckOps.Domain.Entities;

// Observations only: metadata is not proof that a base can reach a replay target.
public sealed class PostgresBackupEvidence : Entity
{
    public Guid CompanyId { get; set; }
    public Guid DatabaseInstanceId { get; set; }
    public Guid BackupId { get; set; }
    public Guid StorageConfigId { get; set; }
    public string CollectorVersion { get; set; } = string.Empty;
    public string State { get; set; } = "pending";
    public string? ReasonCode { get; set; }
    public string? SourceManifestSha256 { get; set; }
    public string? MetadataObjectKey { get; set; }
    public string? MetadataObjectVersion { get; set; }
    public string? MetadataSha256 { get; set; }
    public string? SentinelObjectKey { get; set; }
    public string? SentinelObjectVersion { get; set; }
    public string? SentinelSha256 { get; set; }
    public string? SystemIdentifier { get; set; }
    public int? PgVersion { get; set; }
    public long? Timeline { get; set; }
    public string? StartLsn { get; set; }
    public string? FinishLsn { get; set; }
    public DateTime ObservedAt { get; set; }
}
