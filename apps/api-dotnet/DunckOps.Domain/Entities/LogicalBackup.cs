namespace DunckOps.Domain.Entities;

// Logical dump (pg_dump / mysqldump / mariadb-dump / mongodump) of an external or cloud-managed database
// (RDS, Cloud SQL, Atlas...) where disk and transaction-log access are not available. No PITR: the provider keeps that.
public class LogicalBackup : Entity
{
    public Guid CompanyId { get; set; }
    public Guid DatabaseInstanceId { get; set; }
    public Guid StorageConfigId { get; set; }
    public string Engine { get; set; } = "";
    // pending | running | completed | failed
    public string Status { get; set; } = "pending";
    public string Trigger { get; set; } = "manual";
    public string? ObjectKey { get; set; }
    public string? EncryptedDataKey { get; set; }
    public long? PlainBytes { get; set; }
    public long? CipherBytes { get; set; }
    public string? PlainSha256 { get; set; }
    public string? CipherSha256 { get; set; }
    public string? ObjectVersionId { get; set; }
    // JSON: {"tables":{"schema.table":rows}} observed on the source while dumping.
    public string? SourceManifestJson { get; set; }
    public string? ServerVersion { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public string? ErrorCode { get; set; }
    // not_verified | verified | failed
    public string VerificationStatus { get; set; } = "not_verified";
    public DateTime? VerifiedAt { get; set; }
    public string? VerificationJson { get; set; }
    public DatabaseInstance DatabaseInstance { get; set; } = null!;
}
