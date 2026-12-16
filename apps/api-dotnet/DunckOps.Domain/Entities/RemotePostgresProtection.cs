namespace DunckOps.Domain.Entities;

// Dedicated PostgreSQL collection/catalog. Never register these resources with the global runner.
public sealed class RemotePostgresProtection : Entity
{
    public Guid CompanyId { get; set; }
    public Guid ProjectId { get; set; }
    public Guid ProvisionId { get; set; }
    public Guid ServerId { get; set; }
    public Guid BindingId { get; set; }
    public Guid AgentInstanceId { get; set; }
    public long BindingRevision { get; set; }
    public Guid RequestedByUserId { get; set; }
    public Guid StorageConfigId { get; set; }
    public string SourceContainerId { get; set; } = "";
    public int SourcePort { get; set; }
    public string Image { get; set; } = "";
    public string Major { get; set; } = "";
    public string State { get; set; } = "queued";
    public long Revision { get; set; }
    public DateTime? DispatchedAtUtc { get; set; }
    public DateTime? CheckedAtUtc { get; set; }
    public string? RuntimeContainerId { get; set; }
    public string? VolumeName { get; set; }
    public string? SystemIdentifier { get; set; }
    public int? Timeline { get; set; }
    public long? WalSegmentBytes { get; set; }
    public string StorageSnapshotJson { get; set; } = "";
    public string EncryptedDataKey { get; set; } = "";
}

public sealed class RemotePostgresArchive : Entity
{
    public Guid CompanyId { get; set; }
    public Guid ProtectionId { get; set; }
    public Guid? BackupId { get; set; }
    public string Kind { get; set; } = "wal";
    public string NativeName { get; set; } = "";
    public string BindingSha256 { get; set; } = "";
    public string State { get; set; } = "queued";
    public long Revision { get; set; }
    public string ObjectKey { get; set; } = "";
    public string? PlainSha256 { get; set; }
    public string? CipherSha256 { get; set; }
    public long? PlainBytes { get; set; }
    public long? CipherBytes { get; set; }
    public DateTime? CheckedAtUtc { get; set; }
    public DateTime? VerifiedAtUtc { get; set; }
    public DateTime? UploadLeaseUntilUtc { get; set; }
    public string? StartLsn { get; set; }
    public string? EndLsn { get; set; }
}
