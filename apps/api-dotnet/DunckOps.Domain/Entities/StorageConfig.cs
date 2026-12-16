using System;
using System.Collections.Generic;

namespace DunckOps.Domain.Entities;

public class StorageConfig : Entity
{
    public Guid CompanyId { get; set; }
    public Guid ProjectId { get; set; }
    public string Name { get; set; }
    public Enums.StorageProvider Provider { get; set; }
    public string Endpoint { get; set; }
    public string Bucket { get; set; }
    public string? Region { get; set; }
    public string? Prefix { get; set; }
    // SFTP only: pinned SSH host key (SHA256:...); connections to any other key are refused.
    public string? HostKeyFingerprint { get; set; }
    public Guid AccessKeySecretId { get; set; }
    public Guid SecretKeySecretId { get; set; }
    public Enums.HealthStatus Status { get; set; }
    public DateTime? LastTestedAt { get; set; }
    public Guid? ReplicationStorageConfigId { get; set; }
    public StorageConfig? ReplicationStorageConfig { get; set; }
    public Company Company { get; set; }
    public Project Project { get; set; }
    public Secret AccessKeySecret { get; set; }
    public Secret SecretKeySecret { get; set; }
    public ICollection<DatabaseInstance> Databases { get; set; } = new List<DatabaseInstance>();
    public ICollection<Backup> Backups { get; set; } = new List<Backup>();
}
