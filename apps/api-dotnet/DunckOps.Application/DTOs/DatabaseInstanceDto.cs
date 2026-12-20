using System;
using DunckOps.Domain.Models;

namespace DunckOps.Application.DTOs;

public record DatabaseInstanceDto(
    Guid Id,
    Guid ProjectId,
    Guid? ServerId,
    string Name,
    string Engine,
    string? Version,
    string Host,
    int Port,
    string DatabaseName,
    string Status,
    string Provider,
    Guid? StorageConfigId,
    bool IsClone,
    bool IsTemporary,
    Guid? ClonedFromId,
    Guid? LineageRootId,
    bool IsDefaultBranch,
    bool IsProtectedBranch,
    string BranchRole,
    string ComputeProfile,
    Guid? PromotedFromId,
    DateTime? PromotedAt,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    ProjectSummaryDto? Project = null,
    StorageConfigSummaryDto? StorageConfig = null,
    EngineCapabilities? Capabilities = null,
    string? ConnectionString = null,
    bool BackupEncryptionEnabled = false,
    int? ApplyDelaySeconds = null,
    bool ReplayPaused = false,
    DateTime? ReplayPausedAt = null,
    bool? CopyCompleted = null,
    string? SourceVersion = null,
    string? TargetVersion = null,
    DunckOps.Application.Interfaces.DockerEngineCopyProof? CopyProof = null
)
{
    public Guid? ProtectionJobId { get; init; }
    // Set for a database inside a DunckOps PostgreSQL: backups/PITR come from that server's database.
    public Guid? ClusterDatabaseId { get; init; }
    public string? ClusterDatabaseName { get; init; }
    // Address reachable from the server itself (or the network, when bound to all interfaces).
    public string? PublishedBindAddress { get; init; }
    public int? PublishedPort { get; init; }
    // Internet access through the agent's proxy: port on the server's public address and allowed sources (null = any).
    public bool PublicAccessEnabled { get; init; }
    public int? PublicPort { get; init; }
    public string? PublicAllowedSources { get; init; }
    public string? ProtectionPhase { get; init; }
    public DateTime? ProtectionNextAttemptAtUtc { get; init; }
}

public record ProjectSummaryDto(Guid Id, string Name);
public record StorageConfigSummaryDto(Guid Id, string Name, string Provider, string Status);
