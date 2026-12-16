using System;
using System.Collections.Generic;

namespace DunckOps.Domain.Entities;

public class RestoreJob : Entity
{
    public Guid CompanyId { get; set; }
    public Guid SourceDatabaseId { get; set; }
    public Guid? SourceBackupId { get; set; }
    public Guid? TargetDatabaseId { get; set; }
    public DateTime RestorePoint { get; set; }
    public Enums.JobStatus Status { get; set; }
    public string? ErrorMessage { get; set; }
    public string? Logs { get; set; }
    public int Attempts { get; set; }
    public DateTime? LockedAt { get; set; }
    public string? LockedBy { get; set; }
    public DateTime? LockExpiresAt { get; set; }
    public string? RequestedBy { get; set; }
    public Guid? UserId { get; set; }
    public Guid? ApiKeyId { get; set; }
    public Guid? CorrelationId { get; set; }
    public int? DurationMs { get; set; }
    public bool IsValidation { get; set; }
    public bool IsClone { get; set; }
    public string? ValidationResult { get; set; }
    public string? TargetName { get; set; }
    public Guid? TargetConnectionSecretId { get; set; }
    public string? TargetDataDirectory { get; set; }
    public string? SourceDataDirectory { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public Company Company { get; set; }
    public DatabaseInstance SourceDatabase { get; set; }
    public DatabaseInstance? TargetDatabase { get; set; }
}
