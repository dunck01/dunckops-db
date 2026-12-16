using System;

namespace DunckOps.Domain.Entities;

public sealed class RemotePostgresRestore : Entity
{
    public Guid CompanyId { get; set; }
    public Guid ProjectId { get; set; }
    public Guid ServerId { get; set; }
    public Guid SourceProvisionId { get; set; }
    public Guid BackupId { get; set; }
    public Guid BindingId { get; set; }
    public Guid AgentInstanceId { get; set; }
    public long BindingRevision { get; set; }
    public Guid RequestedByUserId { get; set; }
    public string TargetName { get; set; } = string.Empty;
    public string Image { get; set; } = string.Empty;
    public string Major { get; set; } = string.Empty;
    public string State { get; set; } = "queued";
    public long Revision { get; set; } = 1;
    public DateTime? DispatchedAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    public DateTime? CheckedAtUtc { get; set; }
    public string? TargetContainerId { get; set; }
    public int? TargetPort { get; set; }
    public string? TargetVolumeName { get; set; }
    public string? VerifiedManifestSha256 { get; set; }
    public long? RestoredBytes { get; set; }
    public int? RestoredFileCount { get; set; }
    public string EncryptedPassword { get; set; } = string.Empty;
    public string? ComparisonProof { get; set; }
}
