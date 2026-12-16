using DunckOps.Application.Interfaces;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Cassandra;
using DunckOps.Application.Interfaces.Adapters;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Models;

namespace DunckOps.Infrastructure.Adapters;

// Profile: Apache Cassandra 5.0.x, single node, PasswordAuthenticator. Backup is nodetool snapshot
// (SSTables + schema); point-in-time recovery depends on commitlog archiving verified by the agent.
public class CassandraAdapter(IEnginePreflight preflight, IEncryptionService? encryptionService = null) : IDatabaseEngineAdapter
{
    public DatabaseEngine Engine => DatabaseEngine.Cassandra;

    public async Task<EngineCapabilities> DetectCapabilitiesAsync(DatabaseInstance instance, CancellationToken cancellationToken = default)
    {
        var result = await preflight.RunAsync(instance, cancellationToken);
        return new EngineCapabilities
        {
            Preflight = result,
            SupportsLogicalBackup = false,
            SupportsPhysicalBackup = true,
            SupportsIncrementalBackup = false,
            SupportsPitr = result.SupportsPitr,
            SupportsCloneRestore = true,
            SupportsSchemaBrowser = true,
            SupportsSqlClient = true,
            RequiresReplicaSet = false,
            RequiresWalArchive = false,
            RequiresBinlog = false,
            RequiresCommitlogArchive = true,
            Notes = result.Checks.Where(c => !c.Passed).Select(c => c.Message).ToList()
        };
    }

    public async Task<bool> TestConnectionAsync(DatabaseInstance instance, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var rawEncrypted = instance.ConnectionSecret?.EncryptedValue;
            var raw = !string.IsNullOrEmpty(rawEncrypted) && encryptionService != null ? encryptionService.Decrypt(rawEncrypted) : null;
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            budget.CancelAfter(TimeSpan.FromSeconds(15));
            await using var connection = await CassandraCql.ConnectAsync(instance, raw, budget.Token);
            // Reading the keyspace schema requires an authenticated, authorized session.
            await connection.ExecuteAsync(new SimpleStatement(
                "SELECT keyspace_name FROM system_schema.keyspaces WHERE keyspace_name = ?", instance.DatabaseName), budget.Token);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) when (cancellationToken.IsCancellationRequested) { cancellationToken.ThrowIfCancellationRequested(); throw; }
        catch
        {
            return false;
        }
    }

    public BackupPreviewResult GenerateBackupPreview(DatabaseInstance database)
    {
        return new BackupPreviewResult(
            false,
            "Backup Cassandra usa nodetool snapshot pelo fluxo de operações da engine.",
            null,
            null);
    }

    public RestorePreviewResult GenerateRestorePreview(DatabaseInstance database, string? restorePoint, string? targetDataDirectory, string? backupName = null)
    {
        return new RestorePreviewResult(
            false,
            "Restore Cassandra usa alvo isolado pelo fluxo de operações da engine.",
            null,
            null);
    }
}
