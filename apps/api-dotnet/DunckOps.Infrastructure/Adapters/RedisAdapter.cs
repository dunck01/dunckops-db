using DunckOps.Application.Interfaces;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces.Adapters;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Models;

namespace DunckOps.Infrastructure.Adapters;

public class RedisAdapter : IDatabaseEngineAdapter
{
    public DatabaseEngine Engine => DatabaseEngine.Redis;

    public Task<EngineCapabilities> DetectCapabilitiesAsync(DatabaseInstance instance, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(new EngineCapabilities
        {
            SupportsLogicalBackup = false,
            SupportsPhysicalBackup = false,
            SupportsIncrementalBackup = false,
            SupportsPitr = false,
            SupportsCloneRestore = false,
            SupportsSchemaBrowser = false,
            SupportsSqlClient = false,
            RequiresReplicaSet = false,
            RequiresWalArchive = false,
            RequiresBinlog = false,
            RequiresCommitlogArchive = false,
            Notes = new List<string>
            {
                "Redis adapter is capability-gated for future AOF/RDB support.",
                "Operational backup, restore, PITR, schema browser, and SQL Client actions are blocked."
            }
        });
    }

    public Task<bool> TestConnectionAsync(DatabaseInstance instance, CancellationToken cancellationToken = default)
    {
        return TcpEngineConnectionTester.CanConnectAsync(instance, cancellationToken);
    }

    public BackupPreviewResult GenerateBackupPreview(DatabaseInstance database)
    {
        return new BackupPreviewResult(
            false,
            $"Operação de backup clássico não suportada para {Engine}. Utilize os endpoints de engine-operations.",
            null,
            null);
    }

    public RestorePreviewResult GenerateRestorePreview(DatabaseInstance database, string? restorePoint, string? targetDataDirectory, string? backupName = null)
    {
        return new RestorePreviewResult(
            false,
            $"Operação de restore clássico não suportada para {Engine}. Utilize os endpoints de engine-operations.",
            null,
            null);
    }
}
