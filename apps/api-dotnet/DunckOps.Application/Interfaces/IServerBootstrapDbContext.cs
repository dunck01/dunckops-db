using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Interfaces;

public interface IServerBootstrapDbContext
{
    DbSet<ServerBootstrapOperation> ServerBootstrapOperations { get; }
    Task<int> SaveChangesAsync(CancellationToken cancellationToken);
    void Detach(ServerBootstrapOperation operation);
}
