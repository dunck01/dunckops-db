namespace DunckOps.Domain.Entities;

// A long header identifies bytes, not their record CRCs or temporal coverage.
public sealed class PostgresWalEvidence : Entity
{
    public Guid CompanyId { get; set; }
    public Guid DatabaseInstanceId { get; set; }
    public Guid StorageConfigId { get; set; }
    public Guid WalArchiveArtifactId { get; set; }
    public string CollectorVersion { get; set; } = string.Empty;
    public string State { get; set; } = "pending";
    public string? ReasonCode { get; set; }
    public string SourceSha256 { get; set; } = string.Empty;
    public string? ObjectVersion { get; set; }
    public string? SystemIdentifier { get; set; }
    public int? PgMajor { get; set; }
    public long? Timeline { get; set; }
    public long? SegmentBytes { get; set; }
    public string? PageAddressLsn { get; set; }
    public DateTime ObservedAt { get; set; }
}
