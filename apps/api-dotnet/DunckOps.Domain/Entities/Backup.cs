using System;
using System.Collections.Generic;

namespace DunckOps.Domain.Entities;

public class Backup : Entity
{
    public Guid CompanyId { get; set; }
    public Guid DatabaseInstanceId { get; set; }
    public Guid? StorageConfigId { get; set; }
    public Guid? EncryptionSecretId { get; set; }
    public string BackupName { get; set; } = string.Empty;
    public Enums.BackupType Type { get; set; }
    public string? WalFileName { get; set; }
    public string? StoragePath { get; set; }
    public long? SizeBytes { get; set; }
    public Enums.JobStatus Status { get; set; }
    public string? ErrorMessage { get; set; }
    public string? Logs { get; set; }
    public int Attempts { get; set; }
    public DateTime? LockedAt { get; set; }
    public string? LockedBy { get; set; }
    public DateTime? LockExpiresAt { get; set; }
    public Guid? UserId { get; set; }
    public Guid? ApiKeyId { get; set; }
    public Guid? CorrelationId { get; set; }
    public int? DurationMs { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public bool IsVerified { get; set; }
    public DateTime? VerifiedAt { get; set; }
    public string? ManifestSha256 { get; set; }
    public int? ArtifactCount { get; set; }
    public DateTime? IntegrityVerifiedAt { get; set; }
    public DateTime? IntegrityCheckedAt { get; set; }
    public string? IntegrityError { get; set; }
    public Company Company { get; set; } = null!;
    public DatabaseInstance DatabaseInstance { get; set; } = null!;
    public StorageConfig? StorageConfig { get; set; }
    public Secret? EncryptionSecret { get; set; }
    public ICollection<BackupArtifact> Artifacts { get; set; } = new List<BackupArtifact>();
}
