using System;
using System.Threading;
using System.Threading.Tasks;

namespace DunckOps.Application.Interfaces;

public interface IReplicationService
{
    Task ReplicateDatabaseBackupsAsync(Guid databaseInstanceId, CancellationToken cancellationToken);
    Task<StorageCopyResult> CopyDatabaseStorageAsync(
        Guid databaseInstanceId,
        Guid sourceStorageConfigId,
        Guid targetStorageConfigId,
        CancellationToken cancellationToken);
}

public sealed record StorageCopyResult(int TotalFiles, int CopiedFiles, int VerifiedFiles);
