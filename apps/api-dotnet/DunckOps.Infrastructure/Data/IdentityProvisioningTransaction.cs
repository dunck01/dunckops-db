using DunckOps.Application.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace DunckOps.Infrastructure.Data;

public sealed class IdentityProvisioningTransaction(ApplicationDbContext context) : IIdentityProvisioningTransaction
{
    private IDbContextTransaction? _transaction;

    public async Task BeginAsync(CancellationToken cancellationToken)
    {
        if (_transaction is not null)
            throw new InvalidOperationException("Identity provisioning transaction already started.");
        _transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            await context.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(731904281)", cancellationToken);
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    public Task CommitAsync(CancellationToken cancellationToken) =>
        (_transaction ?? throw new InvalidOperationException("Identity provisioning transaction not started.")).CommitAsync(cancellationToken);

    public async ValueTask DisposeAsync()
    {
        var transaction = _transaction;
        _transaction = null;
        if (transaction is not null)
            await transaction.DisposeAsync();
    }
}
