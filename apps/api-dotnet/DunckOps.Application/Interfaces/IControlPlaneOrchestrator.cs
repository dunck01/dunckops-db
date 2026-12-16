using System.Threading;
using System.Threading.Tasks;
using DunckOps.Domain.Entities;

namespace DunckOps.Application.Interfaces;

public interface IControlPlaneOrchestrator
{
    Task<OrchestratorResult> TestDatabaseConnectionAsync(DatabaseInstance database, CancellationToken cancellationToken);
    Task<OrchestratorResult> CreateManagedDatabaseAsync(DatabaseInstance database, string newDbName, string newUser, string newPassword, CancellationToken cancellationToken);
    Task StopAndRemoveContainerAsync(string containerName, bool removeVolumes = false, CancellationToken cancellationToken = default);
    Task DeleteVolumeAsync(string volumeName, CancellationToken cancellationToken);

    ServiceUserKeyPair GenerateServiceUserKeyPair();
    string GetServiceUserPublicKey(string privateKey);
    Task<ServiceUserProvisioningResult> ProvisionServiceUserAsync(string host, int port, string tempUsername, string? tempPrivateKey, string? tempPassword, string? expectedFingerprint, string publicKey, Guid operationId, Guid attemptId, CancellationToken cancellationToken);
    Task<bool> VerifyServiceUserBootstrapAsync(string host, int port, string username, string privateKey, string expectedFingerprint, Guid operationId, Guid attemptId, CancellationToken cancellationToken);
    Task<BootstrapRecoveryObservation> FenceServiceUserBootstrapAsync(string host, int port, string username, string? privateKey, string? password, string expectedFingerprint, string publicKey, Guid operationId, Guid attemptId, CancellationToken cancellationToken);
    Task<OrchestratorResult> TestSshConnectionAsync(string host, int port, string username, string? privateKey, string? password, string? expectedFingerprint, CancellationToken cancellationToken);
    Task<OrchestratorResult> SetupRemoteWalgAsync(string host, int port, string username, string? privateKey, string? password, string? expectedFingerprint, CancellationToken cancellationToken);
    Task<ReadinessResult> CheckServerReadinessAsync(string host, int port, string username, string? privateKey, string? password, string? expectedFingerprint, CancellationToken cancellationToken);
    string GenerateWalgConfigSnippet(Server server, StorageConfig storageConfig, string pgDataPath);
    Task<OrchestratorResult> VerifyArchiveCommandAsync(Server server, StorageConfig storageConfig, CancellationToken cancellationToken);

    Task<DatabaseSchemaResult> GetDatabaseSchemaAsync(DatabaseInstance database, CancellationToken cancellationToken);
    Task<SqlExecutionResult> ExecuteSqlAsync(DatabaseInstance database, string query, bool readOnly, CancellationToken cancellationToken, int maxRows = 1000, int timeoutSeconds = 30);
    Task<TableDataMutationResult> UpdateTableRowAsync(DatabaseInstance database, string schema, string table, Dictionary<string, object?> key, Dictionary<string, object?> changes, CancellationToken cancellationToken);
    Task<TableDataMutationResult> InsertTableRowAsync(DatabaseInstance database, string schema, string table, Dictionary<string, object?> values, CancellationToken cancellationToken);
    Task<TableDataMutationResult> DeleteTableRowAsync(DatabaseInstance database, string schema, string table, Dictionary<string, object?> key, CancellationToken cancellationToken);
    Task<TableDataMutationResult> DuplicateTableRowAsync(DatabaseInstance database, string schema, string table, Dictionary<string, object?> key, CancellationToken cancellationToken);
    Task<BackupPreviewResult> GetBackupPreviewAsync(DatabaseInstance database, CancellationToken cancellationToken);
    Task<RestorePreviewResult> GetRestorePreviewAsync(DatabaseInstance database, string? restorePoint, string? targetDataDirectory, CancellationToken cancellationToken, string? backupName = null);
    Task<OrchestratorResult> ApplyBackupPolicySettingsAsync(DatabaseInstance database, BackupPolicy policy, CancellationToken cancellationToken);
    Task<OrchestratorResult> VerifyPitrWalArchiveAsync(DatabaseInstance database, CancellationToken cancellationToken);
    Task<OrchestratorResult> RestartDatabaseContainerAsync(DatabaseInstance database, CancellationToken cancellationToken);
}

public record OrchestratorResult(bool Success, string? Error, string? Logs = null, string? Platform = null, string? Status = null, string? Message = null, string? NewFingerprint = null);
// Separate from OrchestratorResult so credentials cannot be mistaken for logs.
public sealed class ServiceUserProvisioningResult
{
    public bool Success { get; init; }
    public bool ExecutionDefinitelyNotStarted { get; init; }
    public string? Error { get; init; }
    public string? HostKeyFingerprint { get; init; }
}
public enum BootstrapRecoveryObservation
{
    Unavailable,
    NotRoot,
    Busy,
    OwnershipConflict,
    InterruptedUnknown,
    ResourcesRemain,
    NeverStartedClean,
    StoppedClean,
    RebootedClean
}
public sealed class ServiceUserKeyPair(string privateKey, string publicKey)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string PrivateKey { get; } = privateKey;
    public string PublicKey { get; } = publicKey;
}
public record ReadinessResult(bool Ready, string? DataDirectoryPath = null, string? NewFingerprint = null);

public record DatabaseSchemaColumn(string Name, string DataType, bool IsNullable, string? DefaultValue, bool IsPrimaryKey);
public record DatabaseSchemaTable(string Schema, string Name, string Type, List<DatabaseSchemaColumn> Columns);
public record DatabaseSchemaResult(bool Success, string? Error, List<DatabaseSchemaTable>? Schema);

public record SqlFieldInfo(string Name, int DataTypeID);
public record SqlExecutionResult(bool Success, string? Error, List<Dictionary<string, object?>>? Rows, int RowCount, List<SqlFieldInfo>? Fields, bool Truncated);
public record TableDataMutationResult(bool Success, string? Error, int AffectedRows);

public record BackupPreviewResult(
    bool Success,
    string? Error,
    string? Command,
    string? Recovery,
    string? ExecutionMode = null,
    string? SourceContainer = null,
    string? PgDataPath = null,
    string? StorageProvider = null,
    string? StorageBucket = null,
    string? StoragePrefix = null
);
public record RestorePreviewResult(bool Success, string? Error, string? Command, string? Recovery);
