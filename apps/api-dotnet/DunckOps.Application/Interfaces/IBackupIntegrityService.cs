using DunckOps.Domain.Entities;

namespace DunckOps.Application.Interfaces;

public interface IBackupIntegrityService
{
    Task VerifyAsync(Backup backup, CancellationToken cancellationToken);
    Task VerifyReplicaAsync(Backup backup, StorageConfig replicaStorage, CancellationToken cancellationToken);
}
