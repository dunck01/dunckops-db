using System.Buffers.Binary;
using System.Security.Cryptography;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace DunckOps.Infrastructure.Services;

public sealed class CompanyQuotaLock(ApplicationDbContext context) : ICompanyQuotaLock
{
    public async Task<ICompanyQuotaLease> AcquireAsync(Guid companyId, CancellationToken cancellationToken)
    {
        if (companyId == Guid.Empty) throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Empresa obrigatória.", "Company required."));
        var transaction = context.Database.CurrentTransaction == null
            ? await context.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, cancellationToken) : null;
        try
        {
            // Stable, separate namespace; hash collisions only serialize unrelated tenants.
            var hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"dunckops:company-quota:{companyId:D}"));
            var key = BinaryPrimitives.ReadInt64BigEndian(hash);
            var acquired = await context.Database.SqlQuery<bool>(
                $"SELECT pg_try_advisory_xact_lock({key}) AS \"Value\"").SingleAsync(cancellationToken);
            if (!acquired)
                throw new ConflictException(
                    "Outra operação de provisionamento ou alteração de capacidade está em andamento nesta empresa. Aguarde a conclusão antes de tentar novamente.",
                    "company_quota.busy");
            return new Lease(transaction);
        }
        catch
        {
            if (transaction != null) await transaction.DisposeAsync();
            throw;
        }
    }

    private sealed class Lease(IDbContextTransaction? transaction) : ICompanyQuotaLease
    {
        public Task CommitAsync(CancellationToken cancellationToken) => transaction?.CommitAsync(cancellationToken) ?? Task.CompletedTask;
        public ValueTask DisposeAsync() => transaction?.DisposeAsync() ?? ValueTask.CompletedTask;
    }
}
