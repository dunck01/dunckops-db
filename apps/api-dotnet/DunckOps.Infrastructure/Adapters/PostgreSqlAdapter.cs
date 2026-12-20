using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Interfaces.Adapters;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Models;
using Npgsql;

namespace DunckOps.Infrastructure.Adapters;

public class PostgreSqlAdapter : IDatabaseEngineAdapter
{
    private readonly IEncryptionService _encryptionService;

    private readonly IEnginePreflight _preflight;
    public PostgreSqlAdapter(IEncryptionService encryptionService, IEnginePreflight? preflight = null)
    {
        _encryptionService = encryptionService;
        _preflight = preflight ?? new EnginePreflight(encryptionService);
    }

    public DatabaseEngine Engine => DatabaseEngine.Postgresql;

    public async Task<EngineCapabilities> DetectCapabilitiesAsync(DatabaseInstance instance, CancellationToken cancellationToken = default)
    {
        var result = await _preflight.RunAsync(instance, cancellationToken);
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
            RequiresWalArchive = true,
            RequiresBinlog = false,
            RequiresCommitlogArchive = false,
            Notes = result.Checks.Where(c => !c.Passed).Select(c => c.Message).ToList()
        };
    }

    public async Task<bool> TestConnectionAsync(DatabaseInstance instance, CancellationToken cancellationToken = default)
    {
        try
        {
            var connectionString = BuildConnectionString(instance);
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            return false;
        }
    }

    public BackupPreviewResult GenerateBackupPreview(DatabaseInstance database)
    {
        var pgDataPath = ResolveDockerPostgresDataPath(database);
        var command = database.Provider is DatabaseProvider.Docker or DatabaseProvider.DockerClone
            ? $"/usr/local/bin/wal-g backup-push {pgDataPath} && WAL_SEG=$(psql -Atq -v ON_ERROR_STOP=1 -c \"SELECT pg_walfile_name(pg_switch_wal());\") && sleep 2 && if [ \"$(psql -Atq -c \"SHOW archive_mode;\")\" != \"on\" ] && [ -n \"$WAL_SEG\" ] && [ -f \"{pgDataPath}/pg_wal/$WAL_SEG\" ]; then /usr/local/bin/wal-g wal-push \"{pgDataPath}/pg_wal/$WAL_SEG\"; fi"
            : $"/usr/local/bin/wal-g backup-push {pgDataPath}";
        var recovery = database.StorageConfig != null ? "archive_command = '/usr/local/bin/wal-g wal-push %p'" : null;
        var sourceContainer = database.Provider is DatabaseProvider.Docker or DatabaseProvider.DockerClone ? database.ResolveContainerName() : null;
        var storage = database.StorageConfig;

        var prefix = storage?.Prefix?.Trim('/') ?? string.Empty;
        var folder = database.Name;
        var fullPrefix = string.IsNullOrEmpty(prefix) ? folder : $"{prefix}/{folder}";

        return new BackupPreviewResult(
            true,
            null,
            command,
            recovery,
            database.Server is null ? "managed_runtime" : "ssh",
            sourceContainer,
            pgDataPath,
            storage?.Provider.ToString().ToLowerInvariant(),
            storage?.Bucket,
            fullPrefix);
    }

    private static string ResolveDockerPostgresDataPath(DatabaseInstance database)
    {
        if (database.Provider is not (DatabaseProvider.Docker or DatabaseProvider.DockerClone))
        {
            return database.Server?.PgDataPath ?? "/var/lib/postgresql/data";
        }

        var majorText = database.Version?.Split('.', StringSplitOptions.RemoveEmptyEntries)[0];
        if (int.TryParse(majorText, out var major) && major >= 18)
        {
            return $"/var/lib/postgresql/{major}/docker";
        }

        return database.Server?.PgDataPath ?? "/var/lib/postgresql/data";
    }

    public RestorePreviewResult GenerateRestorePreview(DatabaseInstance database, string? restorePoint, string? targetDataDirectory, string? backupName = null)
    {
        var selectedBackup = string.IsNullOrWhiteSpace(backupName) ? "LATEST" : backupName;
        var targetDir = targetDataDirectory ?? "/var/lib/postgresql/data";
        var cmd = $"/usr/local/bin/wal-g backup-fetch {ShellQuote(targetDir)} {ShellQuote(selectedBackup)}";
        var recovery = "restore_command = '/usr/local/bin/wal-g wal-fetch %f %p'";
        if (!string.IsNullOrEmpty(restorePoint))
        {
            recovery += $"\nrecovery_target_time = '{restorePoint}'";
            recovery += "\nrecovery_target_action = 'promote'";
        }
        return new RestorePreviewResult(true, null, cmd, recovery);
    }

    private static string ShellQuote(string value) => "'" + value.Replace("'", "'\\''") + "'";

    private string BuildConnectionString(DatabaseInstance instance)
    {
        return ConnectionString(instance, _encryptionService.Decrypt(instance.ConnectionSecret?.EncryptedValue ?? throw new ArgumentException()));
    }

    internal static string ConnectionString(DatabaseInstance instance, string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) throw new ArgumentException();
        NpgsqlConnectionStringBuilder builder;
        if (raw.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase))
        {
            var uri = new Uri(raw);
            var user = uri.UserInfo.Split(':', 2);
            if (user.Length != 2) throw new ArgumentException();
            builder = new NpgsqlConnectionStringBuilder { Host = uri.Host, Port = uri.Port > 0 ? uri.Port : 5432,
                Database = Uri.UnescapeDataString(uri.AbsolutePath.Trim('/')), Username = Uri.UnescapeDataString(user[0]), Password = Uri.UnescapeDataString(user[1]) };
            foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = pair.Split('=', 2);
                if (parts.Length != 2) throw new ArgumentException();
                builder[Uri.UnescapeDataString(parts[0])] = Uri.UnescapeDataString(parts[1]);
            }
        }
        else builder = new NpgsqlConnectionStringBuilder(raw);
        if (string.IsNullOrWhiteSpace(builder.Username)) throw new ArgumentException();
        builder.Database = instance.DatabaseName;
        if (DunckOps.Application.Common.Helpers.ProvisionedDatabaseEndpoint.RegisteredInternal(instance) is { } endpoint)
        { builder.Host = endpoint.Host; builder.Port = endpoint.Port; }
        else if (DunckOps.Application.Common.Helpers.ProvisionedDatabaseEndpoint.PostgresContainerHost(instance) is { } containerHost)
        { builder.Host = containerHost; builder.Port = 5432; }
        else if (instance.Provider is DatabaseProvider.Docker or DatabaseProvider.DockerClone &&
                  string.Equals(System.Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER"), "true", StringComparison.OrdinalIgnoreCase) &&
                  (string.Equals(builder.Host, "localhost", StringComparison.OrdinalIgnoreCase) || builder.Host is "127.0.0.1" or "::1"))
        { builder.Host = instance.ResolveContainerName(); builder.Port = 5432; }
        builder.Timeout = 10;
        builder.CommandTimeout = 3;
        builder.IncludeErrorDetail = false;
        return builder.ConnectionString;
    }

}
