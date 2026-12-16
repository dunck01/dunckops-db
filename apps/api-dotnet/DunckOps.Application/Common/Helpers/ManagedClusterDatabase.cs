using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Common.Helpers;

// A database created inside a DunckOps PostgreSQL ("managed database") is External on the same host/port as its container.
// WAL settings and physical backups (WAL-G, basebackup) are cluster-wide: the container's own database protects it.
public static class ManagedClusterDatabase
{
    public sealed record ClusterHost(Guid Id, string Name);

    public static async Task<ClusterHost?> FindHostAsync(IApplicationDbContext context, DatabaseInstance database, CancellationToken ct)
    {
        if (database.Provider != DatabaseProvider.External || database.Engine != DatabaseEngine.Postgresql || database.LogicalBackupOnly)
            return null;
        return await context.DatabaseInstances.AsNoTracking()
            .Where(d => d.CompanyId == database.CompanyId && d.Id != database.Id && d.Engine == DatabaseEngine.Postgresql &&
                d.Provider != DatabaseProvider.External && d.Host == database.Host && d.Port == database.Port)
            .OrderBy(d => d.CreatedAt)
            .Select(d => new ClusterHost(d.Id, d.Name))
            .FirstOrDefaultAsync(ct);
    }

    public static async Task<bool> SharesClusterAsync(IApplicationDbContext context, DatabaseInstance database, CancellationToken ct) =>
        await FindHostAsync(context, database, ct) != null;

    public static Exception BackupRefused(ClusterHost host) => new Domain.Exceptions.BusinessException(LocalizedText.Select(
        $"Este banco fica dentro do PostgreSQL \"{host.Name}\": o backup físico e o PITR são do servidor inteiro e já vêm dos backups de \"{host.Name}\". Faça o backup por lá.",
        $"This database lives inside the PostgreSQL \"{host.Name}\": physical backup and PITR cover the whole server and come from \"{host.Name}\" backups. Run the backup there."),
        "backup.managed_by_cluster");
}
