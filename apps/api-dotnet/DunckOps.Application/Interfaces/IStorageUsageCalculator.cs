using DunckOps.Domain.Entities;

namespace DunckOps.Application.Interfaces;

public interface IStorageUsageCalculator
{
    Task<long> GetArchivedStorageBytesAsync(DatabaseInstance database, CancellationToken cancellationToken);
}
