using DunckOps.Application.Interfaces;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces.Adapters;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Models;
using MongoDB.Bson;
using MongoDB.Driver;

namespace DunckOps.Infrastructure.Adapters;

public class MongoDbAdapter(IEnginePreflight preflight, IEncryptionService? encryptionService = null) : IDatabaseEngineAdapter
{
    public DatabaseEngine Engine => DatabaseEngine.Mongodb;

    public async Task<EngineCapabilities> DetectCapabilitiesAsync(DatabaseInstance instance, CancellationToken cancellationToken = default)
    {
        var result = await preflight.RunAsync(instance, cancellationToken);
        return new EngineCapabilities
        {
            Preflight = result,
            SupportsLogicalBackup = true,
            SupportsPhysicalBackup = false,
            SupportsIncrementalBackup = false,
            SupportsPitr = result.SupportsPitr,
            SupportsCloneRestore = true,
            SupportsSchemaBrowser = true,
            SupportsSqlClient = true,
            RequiresReplicaSet = true,
            RequiresWalArchive = false,
            RequiresBinlog = false,
            RequiresCommitlogArchive = false,
            Notes = result.Checks.Where(c => !c.Passed).Select(c => c.Message).ToList()
        };
    }

    public async Task<bool> TestConnectionAsync(DatabaseInstance instance, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var rawEncrypted = instance.ConnectionSecret?.EncryptedValue;
            var connectionString = !string.IsNullOrEmpty(rawEncrypted) && encryptionService != null
                ? encryptionService.Decrypt(rawEncrypted)
                : null;

            connectionString = QueryConnectionStrings.Mongo(instance, connectionString, cancellationToken);

            var settings = MongoClientSettings.FromConnectionString(connectionString);
            settings.ServerSelectionTimeout = System.TimeSpan.FromSeconds(5);
            var client = new MongoClient(settings);
            var targetDb = client.GetDatabase(instance.DatabaseName);
            using var cursor = await targetDb.ListCollectionNamesAsync(cancellationToken: cancellationToken);
            await cursor.MoveNextAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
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
        var containerName = database.ResolveContainerName();
        const string dataPath = "/data/db";
        const string command = "mongodump --host='<replicaSet>/<host>:<port>' --username='<user>' --authenticationDatabase=admin --oplog --archive='<backup_path>/backup.archive'";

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
