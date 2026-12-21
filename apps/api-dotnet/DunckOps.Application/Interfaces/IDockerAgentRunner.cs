using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Queries.Metrics;

namespace DunckOps.Application.Interfaces;

public record DockerContainerDto(
    string Id,
    string Name,
    string Image,
    string Ports,
    string? IpAddress,
    IReadOnlyDictionary<string, string>? Labels,
    string? State = null
);

public record PostgresRuntimeVersionDto(int Major, bool IsLatest, bool IsAvailableLocally);
// Kind: "update" or "rollback"; null from agents that predate rollback (update).
public record SystemUpdateOperationDto(string OperationId, string TargetVersion, string State, string Code, string? Kind = null);

public sealed record DockerPublishedEndpoint(string BindAddress, int Port);
public sealed record DockerPublicAccessState(bool Enabled, int? PublicPort, string? Allow, bool Running);

public interface IDockerAgentRunner
{
    Task StopAndRemoveContainerAsync(string containerName, bool removeVolumes = false, CancellationToken cancellationToken = default);
    Task StartContainerAsync(string containerName, CancellationToken cancellationToken);
    Task RestartContainerAsync(string containerName, CancellationToken cancellationToken);
    Task DeleteVolumeAsync(string volumeName, CancellationToken cancellationToken);
    // Removes one folder inside the local backups volume as root (WAL-G/runtime files the API uid cannot delete).
    Task PurgeLocalBackupPathAsync(string relativePath, CancellationToken cancellationToken) => throw new NotSupportedException();
    Task<IEnumerable<DockerContainerDto>> ListContainersAsync(bool all, CancellationToken cancellationToken);
    Task<IReadOnlyList<PostgresRuntimeVersionDto>> GetPostgresRuntimeVersionsAsync(CancellationToken cancellationToken);
    Task<IReadOnlyDictionary<string, string>> GetContainerEnvAsync(string containerId, CancellationToken cancellationToken);
    Task<RunnerResult> RunBackupRuntimeCommandAsync(string command, IReadOnlyDictionary<string, string> environment, CancellationToken cancellationToken);
    Task<DockerPostgresCloneResult> CreatePostgresCloneAsync(DockerPostgresCloneRequest request, CancellationToken cancellationToken);
    Task<DockerPostgresStandbyStatus> GetPostgresStandbyStatusAsync(string containerName, CancellationToken cancellationToken);
    Task PausePostgresStandbyAsync(string containerName, CancellationToken cancellationToken);
    Task ResumePostgresStandbyAsync(string containerName, CancellationToken cancellationToken);
    Task UpdatePostgresStandbyDelayAsync(string containerName, string applyDelay, CancellationToken cancellationToken);
    Task PromotePostgresStandbyAsync(string containerName, string? recoveryTargetTime, bool catchUp, CancellationToken cancellationToken);
    Task<PostgresImportPreflightResult> PreflightPostgresImportAsync(PostgresImportConnection source, CancellationToken cancellationToken);
    Task ExecutePostgresImportAsync(DockerPostgresImportRequest request, CancellationToken cancellationToken);
    Task<RunnerResult> ExecInContainerAsync(string containerName, string[] command, string? user = null, CancellationToken cancellationToken = default);
    Task<SystemUpdateOperationDto> TriggerSystemUpdateAsync(string targetVersion, CancellationToken cancellationToken);
    Task<SystemUpdateOperationDto?> GetSystemUpdateOperationAsync(CancellationToken cancellationToken);
    // The release a rollback would return to (previous release images kept on the server), or null.
    Task<string?> GetRollbackTargetAsync(CancellationToken cancellationToken) => Task.FromResult<string?>(null);
    Task<SystemUpdateOperationDto> TriggerSystemRollbackAsync(string targetVersion, bool restoreControlDb, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
    Task<HostMetricSnapshotDto?> GetHostMetricsAsync(CancellationToken cancellationToken);
    Task<DockerEngineContainerResult> CreateEngineContainerAsync(DockerEngineContainerRequest request, CancellationToken cancellationToken);
    Task CleanupEngineContainerAsync(DockerEngineContainerResult result, Guid companyId, CancellationToken cancellationToken)
        => Task.FromException(new NotSupportedException("Owned provisioning cleanup unavailable."));
    Task<DockerPublishedEndpoint?> GetContainerPublishedEndpointAsync(string containerName, int internalPort, CancellationToken cancellationToken);
    // Internet access through the agent's proxy container; the database container is not touched.
    Task<DockerPublicAccessState> SetPublicAccessAsync(string containerName, bool enabled, int internalPort, int? publicPort, string? allow,
        CancellationToken cancellationToken) => throw new NotSupportedException();
}

public sealed record DockerEngineContainerRequest(
    string Engine,
    string Name,
    string? Version,
    string? DatabaseName,
    string? Username,
    string? Password,
    Guid CompanyId,
    string? SourceConnectionString = null,
    Guid? OperationId = null,
    Guid? ProjectId = null
)
{ public override string ToString() => nameof(DockerEngineContainerRequest); }

public sealed record DockerEngineContainerResult(
    string ContainerId,
    string ContainerName,
    int HostPort,
    int InternalPort,
    string Engine,
    string Image,
    string DatabaseName,
    string Username,
    string TargetVersion,
    bool CopyCompleted = false,
    string? SourceVersion = null,
    string? VolumeName = null,
    string? OperationId = null,
    DockerEngineCopyProof? CopyProof = null,
    bool Encrypt = true,
    bool TrustServerCertificate = false,
    string? BindAddress = null,
    string? TlsHostname = null,
    bool BackupIntegrationAvailable = false,
    bool InitialFullVerified = false,
    bool EmptyTargetVerified = false
);

public sealed record DockerEngineCopyProof(string Format, string ExportToolVersion, string ImportToolVersion,
    string DumpSha256, long TransferredBytes, string Encoding, string Collation, int TableCount);

public sealed record DockerPostgresCloneRequest(
    string SourceContainer,
    string CloneName,
    string BackupName,
    string? RecoveryTargetTime,
    string? SourceDatabaseName,
    string? DatabaseName,
    string? Username,
    string? Password,
    string? SourceMode,
    string? ComputeProfile,
    IReadOnlyDictionary<string, string> Environment,
    bool DisableArchive = false,
    bool KeepStandby = false,
    string? ApplyDelay = null,
    Guid? CompanyId = null
);

public sealed record DockerPostgresStandbyStatus(
    bool InRecovery,
    bool ReplayPaused,
    DateTime? LastReplayAt,
    string? ReplayLsn,
    string? ApplyDelay,
    int? LagSeconds
);

public sealed record DockerPostgresCloneResult(
    string ContainerName,
    string VolumeName,
    int HostPort,
    string Logs,
    string? BindAddress = null
);

public sealed record PostgresImportConnection(
    string Host,
    int Port,
    string Database,
    string Username,
    string Password
);

public sealed record PostgresImportPreflightResult(
    int ServerMajor,
    string ServerVersion,
    string Encoding,
    IReadOnlyList<string> Extensions,
    bool RequiresVersionUpgrade = false,
    int RecommendedTargetMajor = 0
);

public sealed record DockerPostgresImportRequest(
    PostgresImportConnection Source,
    PostgresImportConnection Target,
    int ServerMajor,
    IReadOnlyList<string> RequiredExtensions,
    // Lets the agent copy over the internal Docker network instead of the published host port (host firewalls drop it).
    string? TargetContainer = null
);
