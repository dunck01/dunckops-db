namespace DunckOps.Application.Interfaces;

public sealed record StorageMigrationRequest(
    Guid DatabaseId,
    Guid SourceStorageConfigId,
    Guid TargetStorageConfigId,
    Guid UserId);

public sealed record StorageMigrationResult(
    Guid DatabaseId,
    Guid SourceStorageConfigId,
    Guid TargetStorageConfigId,
    Guid BaseBackupId,
    bool BaseBackupEnqueued);

public sealed class StorageRuntimeRollbackException : Exception
{
    public StorageRuntimeRollbackException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public interface IStorageMigrationService
{
    Task<StorageMigrationResult> ExecuteAsync(
        StorageMigrationRequest request,
        CancellationToken cancellationToken);
}
