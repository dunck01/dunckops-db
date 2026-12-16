namespace DunckOps.Domain.Entities;

public class BackupArtifact : Entity
{
    public Guid CompanyId { get; set; }
    public Guid BackupId { get; set; }
    public Guid StorageConfigId { get; set; }
    public string ObjectKey { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = string.Empty;
    public DateTime ChecksumVerifiedAt { get; set; }
    public Guid? ReplicaStorageConfigId { get; set; }
    public DateTime? ReplicaVerifiedAt { get; set; }
    public string? ReplicationError { get; set; }

    public Backup Backup { get; set; } = null!;
    public Company Company { get; set; } = null!;
    public StorageConfig StorageConfig { get; set; } = null!;
    public StorageConfig? ReplicaStorageConfig { get; set; }
}
