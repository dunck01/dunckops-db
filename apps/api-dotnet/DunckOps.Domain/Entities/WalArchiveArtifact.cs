using System;

namespace DunckOps.Domain.Entities;

public class WalArchiveArtifact : Entity
{
    public Guid CompanyId { get; set; }
    public Guid DatabaseInstanceId { get; set; }
    public Guid StorageConfigId { get; set; }
    public string ObjectKey { get; set; } = string.Empty;
    public string? ObjectVersion { get; set; }
    public string? ETag { get; set; }
    public string? Timeline { get; set; }
    public string? Segment { get; set; }
    public long SizeBytes { get; set; }
    public DateTime ObjectLastModifiedAt { get; set; }
    public string? Sha256 { get; set; }
    public DateTime? ChecksumVerifiedAt { get; set; }
    public DateTime LastObservedAt { get; set; }
    public Guid? ReplicaStorageConfigId { get; set; }
    public DateTime? ReplicaVerifiedAt { get; set; }
    public string? ReplicationError { get; set; }

    public Company Company { get; set; } = null!;
    public DatabaseInstance DatabaseInstance { get; set; } = null!;
    public StorageConfig StorageConfig { get; set; } = null!;
}
