namespace DunckOps.Domain.Entities;

// Isolated recovery from verified external PostgreSQL objects. Never replaces the source cluster.
public sealed class RemotePostgresRecovery : Entity
{
    public Guid CompanyId { get; set; }
    public Guid ProjectId { get; set; }
    public Guid ServerId { get; set; }
    public Guid ProvisionId { get; set; }
    public Guid ProtectionId { get; set; }
    public Guid BackupId { get; set; }
    public Guid ArchiveId { get; set; }
    public Guid BindingId { get; set; }
    public Guid AgentInstanceId { get; set; }
    public long BindingRevision { get; set; }
    public Guid RequestedByUserId { get; set; }
    public string TargetName { get; set; } = "";
    public string Image { get; set; } = "";
    public string Major { get; set; } = "";
    public string? RecoveryTargetLsn { get; set; }
    public string State { get; set; } = "queued";
    public long Revision { get; set; }
    public DateTime? DispatchedAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    public DateTime? CheckedAtUtc { get; set; }
    public string? TargetContainerId { get; set; }
    public int? TargetPort { get; set; }
    public string? TargetVolumeName { get; set; }
    public string? ReplayLsn { get; set; }
    public string EncryptedPassword { get; set; } = "";
    public string? ProofJson { get; set; }
}

// Archive-fed standby. No replication slot and no source configuration change.
public sealed class RemotePostgresStandby : Entity
{
    public Guid CompanyId { get; set; }
    public Guid ProjectId { get; set; }
    public Guid ServerId { get; set; }
    public Guid ProvisionId { get; set; }
    public Guid ProtectionId { get; set; }
    public Guid BackupId { get; set; }
    public Guid ArchiveId { get; set; }
    public Guid BindingId { get; set; }
    public Guid AgentInstanceId { get; set; }
    public long BindingRevision { get; set; }
    public Guid RequestedByUserId { get; set; }
    public string TargetName { get; set; } = "";
    public string Image { get; set; } = "";
    public string Major { get; set; } = "";
    public string State { get; set; } = "queued";
    public long Revision { get; set; }
    public DateTime? DispatchedAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    public DateTime? CheckedAtUtc { get; set; }
    public string? TargetContainerId { get; set; }
    public int? TargetPort { get; set; }
    public string? TargetVolumeName { get; set; }
    public string? ReplayLsn { get; set; }
    public string? StagedWalJson { get; set; }
    public string EncryptedPassword { get; set; } = "";
}

public sealed class RemotePostgresRetentionPolicy : Entity
{
    public Guid CompanyId { get; set; }
    public Guid ProvisionId { get; set; }
    public bool Enabled { get; set; }
    public int KeepVerifiedBases { get; set; }
    public bool RemoveExpiredLocalVolumes { get; set; }
    public long Revision { get; set; }
}

// One physical deletion attempt. Uncertain results are reconciled, never retried.
public sealed class RemotePostgresRetentionAction : Entity
{
    public Guid CompanyId { get; set; }
    public Guid ProvisionId { get; set; }
    public Guid ProtectionId { get; set; }
    public Guid ArchiveId { get; set; }
    public string State { get; set; } = "queued";
    public long Revision { get; set; }
    public DateTime? DispatchedAtUtc { get; set; }
    public DateTime? CheckedAtUtc { get; set; }
    public string? ResultCode { get; set; }
}
