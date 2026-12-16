namespace DunckOps.Domain.Entities;

// Independent from global-agent backups. Queued intent and dispatch fence survive panel/worker restarts.
public sealed class RemotePostgresBackup : Entity
{
    public Guid CompanyId { get; set; }
    public Guid ProjectId { get; set; }
    public Guid ProvisionId { get; set; }
    public Guid ServerId { get; set; }
    public Guid BindingId { get; set; }
    public Guid AgentInstanceId { get; set; }
    public long BindingRevision { get; set; }
    public Guid RequestedByUserId { get; set; }
    public string SourceContainerId { get; set; } = "";
    public int SourcePort { get; set; }
    public string Image { get; set; } = "";
    public string Major { get; set; } = "";
    public string State { get; set; } = "queued";
    public long Revision { get; set; }
    public DateTime? DispatchedAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    public DateTime? CheckedAtUtc { get; set; }
    public string? RuntimeContainerId { get; set; }
    public string? VolumeName { get; set; }
    public string? ManifestSha256 { get; set; }
    public long? SizeBytes { get; set; }
    public int? FileCount { get; set; }
    // Optional lab reference, captured once before dispatch. Never reconstructed from the live source.
    public int? FixtureRowCount { get; set; }
    public string? FixtureChecksumMd5 { get; set; }
    public DateTime? FixtureCapturedAtUtc { get; set; }
}

public sealed class RemotePostgresBackupWorkerHeartbeat
{
    public int Id { get; set; } = 1;
    public DateTime SeenAtUtc { get; set; }
}
