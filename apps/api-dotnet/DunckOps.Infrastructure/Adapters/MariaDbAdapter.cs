using DunckOps.Application.Interfaces;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces.Adapters;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Models;

namespace DunckOps.Infrastructure.Adapters;

public class MariaDbAdapter(MySqlConnectionDiagnostic diagnostic, IEnginePreflight preflight) : IDatabaseEngineAdapter
{
    public DatabaseEngine Engine => DatabaseEngine.Mariadb;

    public async Task<EngineCapabilities> DetectCapabilitiesAsync(DatabaseInstance instance, CancellationToken cancellationToken = default)
    {
        var result = await preflight.RunAsync(instance, cancellationToken);
        return new EngineCapabilities
        {
            Preflight = result,
            SupportsLogicalBackup = true,
            SupportsPhysicalBackup = true,
            SupportsIncrementalBackup = true,
            SupportsPitr = result.SupportsPitr,
            SupportsCloneRestore = true,
            SupportsSchemaBrowser = true,
            SupportsSqlClient = true,
            RequiresReplicaSet = false,
            RequiresWalArchive = false,
            RequiresBinlog = true,
            RequiresCommitlogArchive = false,
            Notes = result.Checks.Where(c => !c.Passed).Select(c => c.Message).ToList()
        };
    }

    public Task<bool> TestConnectionAsync(DatabaseInstance instance, CancellationToken cancellationToken = default)
    {
        return diagnostic.TestInstanceAsync(instance, cancellationToken);
    }

    public BackupPreviewResult GenerateBackupPreview(DatabaseInstance database)
    {
        var containerName = database.ResolveContainerName();
        const string dataPath = "/var/lib/mysql";

        var command = "mariadb-dump --user='<user>' --password --single-transaction --quick '<database>' > '<backup_path>/backup.sql'";

        return new BackupPreviewResult(
            true,
            null,
            command,
            null,
            database.Server is null ? "managed_runtime" : "ssh",
            containerName,
            dataPath);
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
