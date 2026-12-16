using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Interfaces.Adapters;
using DunckOps.Domain;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Entities;
using DunckOps.Infrastructure.Runners;
using DunckOps.Infrastructure.Adapters;
using Npgsql;
using System.Data.Common;
using MySqlConnector;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;

namespace DunckOps.Infrastructure.Services;

public class ControlPlaneOrchestrator : IControlPlaneOrchestrator
{
    private readonly IDockerAgentRunner _dockerRunner;
    private readonly ISshRunner _sshRunner;
    private readonly IEncryptionService _encryptionService;
    private readonly Microsoft.Extensions.Configuration.IConfiguration _configuration;
    private readonly IEngineAdapterRegistry _engineAdapterRegistry;

    public ControlPlaneOrchestrator(
        IDockerAgentRunner dockerRunner,
        ISshRunner sshRunner,
        IEncryptionService encryptionService,
        Microsoft.Extensions.Configuration.IConfiguration configuration,
        IEngineAdapterRegistry engineAdapterRegistry)
    {
        _dockerRunner = dockerRunner;
        _sshRunner = sshRunner;
        _encryptionService = encryptionService;
        _configuration = configuration;
        _engineAdapterRegistry = engineAdapterRegistry;
    }
    public async Task<OrchestratorResult> TestDatabaseConnectionAsync(DatabaseInstance database, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await EnsureDockerDatabaseIsRunningAsync(database, cancellationToken);

        try
        {

            if (database.Engine != DatabaseEngine.Postgresql)
            {
                var success = await _engineAdapterRegistry.GetAdapter(database.Engine).TestConnectionAsync(database, cancellationToken);
                return new OrchestratorResult(success, success ? null : DunckOps.Application.Common.Helpers.LocalizedText.Select("Conexão autenticada indisponível. Verifique credenciais, TLS e certificado.", "Authenticated connection unavailable. Check credentials, TLS and certificate."), Status: success ? "healthy" : "unhealthy");
            }
            string connectionString = BuildConnectionString(database, cancellationToken);
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var cmd = new NpgsqlCommand("SELECT current_database(), current_setting('server_version');", connection);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);

            if (await reader.ReadAsync(cancellationToken))
            {
                var dbName = reader.GetString(0);
                var version = reader.GetString(1);
                return new OrchestratorResult(true, null, null, version, "healthy", "Connection OK");
            }
            return new OrchestratorResult(false, "Could not read from database");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            return new OrchestratorResult(false, DunckOps.Application.Common.Helpers.LocalizedText.Select("Conexão indisponível. Verifique credenciais, TLS e certificado.", "Connection unavailable. Check credentials, TLS and certificate."));
        }
    }

    public async Task<OrchestratorResult> CreateManagedDatabaseAsync(DatabaseInstance database, string newDbName, string newUser, string newPassword, CancellationToken cancellationToken)
    {
        if (database.Engine != DatabaseEngine.Postgresql)
            throw new NotSupportedException(LocalizedText.Select($"Criacao de banco gerenciado nao suportada para {database.Engine}.", $"Managed database creation is not supported for {database.Engine}."));
        var adminConnectionString = new NpgsqlConnectionStringBuilder(BuildConnectionString(database))
        {
            Database = "postgres"
        }.ConnectionString;

        try
        {
            await using var connection = new NpgsqlConnection(adminConnectionString);
            await connection.OpenAsync(cancellationToken);

            // Create user
            if (!string.IsNullOrEmpty(newUser) && !string.IsNullOrEmpty(newPassword))
            {
                await using var cmdCheckUser = new NpgsqlCommand($"SELECT 1 FROM pg_roles WHERE rolname = '{newUser}'", connection);
                var userExists = await cmdCheckUser.ExecuteScalarAsync(cancellationToken) != null;

                if (!userExists)
                {
                    await using var cmdCreateUser = new NpgsqlCommand($"CREATE USER \"{newUser}\" WITH PASSWORD '{newPassword}'", connection);
                    await cmdCreateUser.ExecuteNonQueryAsync(cancellationToken);
                }
            }

            // Create DB
            await using var cmdCheckDb = new NpgsqlCommand($"SELECT 1 FROM pg_database WHERE datname = '{newDbName}'", connection);
            var dbExists = await cmdCheckDb.ExecuteScalarAsync(cancellationToken) != null;

            if (!dbExists)
            {
                string ownerPart = !string.IsNullOrEmpty(newUser) ? $" OWNER \"{newUser}\"" : "";
                await using var cmdCreateDb = new NpgsqlCommand($"CREATE DATABASE \"{newDbName}\"{ownerPart}", connection);
                await cmdCreateDb.ExecuteNonQueryAsync(cancellationToken);
            }

            var databaseConnectionString = new NpgsqlConnectionStringBuilder(adminConnectionString)
            {
                Database = newDbName
            }.ConnectionString;
            await using var databaseConnection = new NpgsqlConnection(databaseConnectionString);
            await databaseConnection.OpenAsync(cancellationToken);
            await using var extensionCommand = new NpgsqlCommand(
                """
                CREATE EXTENSION IF NOT EXISTS pg_stat_statements;
                DO $verify_query_performance$
                BEGIN
                    IF position('pg_stat_statements' IN current_setting('shared_preload_libraries')) = 0 THEN
                        RAISE EXCEPTION 'pg_stat_statements is not preloaded by the managed PostgreSQL instance';
                    END IF;
                END
                $verify_query_performance$;
                """,
                databaseConnection);
            await extensionCommand.ExecuteNonQueryAsync(cancellationToken);

            return new OrchestratorResult(true, null, null, null, "created", "Managed database created");
        }
        catch (Exception ex)
        {
            return new OrchestratorResult(false, ex.Message);
        }
    }

    public async Task StopAndRemoveContainerAsync(string containerName, bool removeVolumes = false, CancellationToken cancellationToken = default)
    {
        await _dockerRunner.StopAndRemoveContainerAsync(containerName, removeVolumes, cancellationToken);
    }

    public async Task DeleteVolumeAsync(string volumeName, CancellationToken cancellationToken)
    {
        await _dockerRunner.DeleteVolumeAsync(volumeName, cancellationToken);
    }

    public async Task<OrchestratorResult> TestSshConnectionAsync(string host, int port, string username, string? privateKey, string? password, string? expectedFingerprint, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _sshRunner.RunCommandAsync(host, port, username, privateKey, password, "uname -a", expectedFingerprint, cancellationToken);
            string? newFingerprint = string.IsNullOrEmpty(expectedFingerprint) ? result.Fingerprint : null;
            return new OrchestratorResult(result.Code == 0, result.Code != 0 ? result.StdErr : null, null, result.StdOut, "success", "SSH Connection OK", newFingerprint);
        }
        catch (Exception ex)
        {
            return new OrchestratorResult(false, ex.Message);
        }
    }

    public ServiceUserKeyPair GenerateServiceUserKeyPair()
    {
        using var generatedKey = System.Security.Cryptography.RSA.Create(3072);
        var privateKeyPem = generatedKey.ExportRSAPrivateKeyPem();
        return new ServiceUserKeyPair(privateKeyPem, GetServiceUserPublicKey(privateKeyPem));
    }

    public string GetServiceUserPublicKey(string privateKey)
    {
        using var privateKeyStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(privateKey));
        using var sshKey = new Renci.SshNet.PrivateKeyFile(privateKeyStream);
        var publicKeyData = new Renci.SshNet.Security.KeyHostAlgorithm("ssh-rsa", sshKey.Key).Data;
        return "ssh-rsa " + Convert.ToBase64String(publicKeyData);
    }

    public async Task<ServiceUserProvisioningResult> ProvisionServiceUserAsync(string host, int port, string tempUsername, string? tempPrivateKey, string? tempPassword, string? expectedFingerprint, string publicKey, Guid operationId, Guid attemptId, CancellationToken cancellationToken)
    {
        if (!ServerBootstrapProtocol.IsValid(publicKey, operationId, attemptId))
            return new ServiceUserProvisioningResult { Success = false };
        var script = ServerBootstrapProtocol.Provision(publicKey, operationId, attemptId);
        try
        {
            // If a fingerprint was confirmed, verify it before authentication and upload.
            var result = await _sshRunner.UploadAndExecuteScriptAsync(host, port, tempUsername, tempPrivateKey, tempPassword, script, expectedFingerprint, cancellationToken, TimeSpan.FromMinutes(2));

            if (result.Code == 10)
                return new ServiceUserProvisioningResult { Success = false, ExecutionDefinitelyNotStarted = true, Error = "not_root" };
            if (result.Code != 0)
            {
                return new ServiceUserProvisioningResult { Success = false, Error = result.StdErr };
            }

            return new ServiceUserProvisioningResult
            {
                Success = true,
                HostKeyFingerprint = result.Fingerprint
            };
        }
        catch (SshBeforeExecutionException)
        {
            return new ServiceUserProvisioningResult { Success = false, ExecutionDefinitelyNotStarted = true };
        }
        catch (Exception ex)
        {
            return new ServiceUserProvisioningResult { Success = false, Error = ex.Message };
        }
    }

    public async Task<BootstrapRecoveryObservation> FenceServiceUserBootstrapAsync(string host, int port, string username,
        string? privateKey, string? password, string expectedFingerprint, string publicKey, Guid operationId, Guid attemptId,
        CancellationToken cancellationToken)
    {
        if (!ServerBootstrapProtocol.IsValid(publicKey, operationId, attemptId)) return BootstrapRecoveryObservation.Unavailable;
        var script = ServerBootstrapProtocol.Fence(publicKey, operationId, attemptId);
        var encoded = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(script));
        var command = $"printf %s '{encoded}' | /usr/bin/base64 -d | /usr/bin/env -i PATH=/usr/sbin:/usr/bin:/sbin:/bin /bin/bash";
        try
        {
            var result = await _sshRunner.RunCommandAsync(host, port, username, privateKey, password, command,
                expectedFingerprint, cancellationToken, TimeSpan.FromSeconds(15));
            if (result.Code != 0 || result.Fingerprint != expectedFingerprint) return BootstrapRecoveryObservation.Unavailable;
            return result.StdOut switch
            {
                "not_root" => BootstrapRecoveryObservation.NotRoot,
                "busy" => BootstrapRecoveryObservation.Busy,
                "ownership_conflict" => BootstrapRecoveryObservation.OwnershipConflict,
                "interrupted_unknown" => BootstrapRecoveryObservation.InterruptedUnknown,
                "resources_remain" => BootstrapRecoveryObservation.ResourcesRemain,
                "never_started_clean" => BootstrapRecoveryObservation.NeverStartedClean,
                "stopped_clean" => BootstrapRecoveryObservation.StoppedClean,
                "rebooted_clean" => BootstrapRecoveryObservation.RebootedClean,
                _ => BootstrapRecoveryObservation.Unavailable
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch { return BootstrapRecoveryObservation.Unavailable; }
    }

    public async Task<bool> VerifyServiceUserBootstrapAsync(string host, int port, string username, string privateKey,
        string expectedFingerprint, Guid operationId, Guid attemptId, CancellationToken cancellationToken)
    {
        if (operationId == Guid.Empty || attemptId == Guid.Empty) return false;
        var path = $"/home/db-pitr-agent/.dunckops-bootstrap/{operationId:N}.done";
        var proof = $"{operationId:D}:{attemptId:D}";
        // Check bounded proof on the host; do not return arbitrary file contents to the panel.
        var command = $"if [ -f '{path}' ] && [ ! -L '{path}' ] && [ \"$(wc -c < '{path}')\" -eq 74 ] && [ \"$(head -c 75 -- '{path}')\" = '{proof}' ]; then printf verified; else exit 44; fi";
        try
        {
            var result = await _sshRunner.RunCommandAsync(host, port, username, privateKey, null, command, expectedFingerprint, cancellationToken, TimeSpan.FromSeconds(15));
            return result.Code == 0 && result.Fingerprint == expectedFingerprint && result.StdOut == "verified";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch { return false; }
    }

    public async Task<OrchestratorResult> SetupRemoteWalgAsync(string host, int port, string username, string? privateKey, string? password, string? expectedFingerprint, CancellationToken cancellationToken)
    {
        // Usamos checksum do binário oficial do WAL-G v3.0.3 ubuntu-20.04-amd64
        string script = @"#!/bin/bash
set -e
echo 'Checking for WAL-G...'
if ! command -v wal-g >/dev/null 2>&1; then
  echo 'Installing WAL-G...'
  ARCH=$(uname -m)
  if [ ""$ARCH"" = ""aarch64"" ]; then
    ARCH=""arm64"";
  elif [ ""$ARCH"" = ""x86_64"" ]; then
    ARCH=""amd64"";
  fi

  URL=""https://github.com/wal-g/wal-g/releases/download/v3.0.3/wal-g-pg-ubuntu-20.04-${ARCH}.tar.gz""
  EXPECTED_SHA256_AMD64=""5bdc915bb0377cfbf4bc3d6c703b44b82dbecabdc6db15ab7a7ce1c2727192a5""

  curl -L $URL -o /tmp/wal-g.tar.gz

  if [ ""$ARCH"" = ""amd64"" ]; then
    echo ""$EXPECTED_SHA256_AMD64  /tmp/wal-g.tar.gz"" | sha256sum -c - || { echo 'Checksum validation failed!'; rm -f /tmp/wal-g.tar.gz; exit 1; }
  fi

  tar -xzf /tmp/wal-g.tar.gz -C /tmp
  mv /tmp/wal-g-pg-ubuntu-20.04-${ARCH} /usr/local/bin/wal-g
  chmod +x /usr/local/bin/wal-g
  rm -f /tmp/wal-g.tar.gz
else
  echo 'WAL-G already installed.'
fi
wal-g --version
";
        try
        {
            var result = await _sshRunner.UploadAndExecuteScriptAsync(host, port, username, privateKey, password, script, expectedFingerprint, cancellationToken);
            string? newFingerprint = string.IsNullOrEmpty(expectedFingerprint) ? result.Fingerprint : null;
            return new OrchestratorResult(result.Code == 0, result.Code != 0 ? result.StdErr : null, result.StdOut, null, "success", "WAL-G Installed", newFingerprint);
        }
        catch (Exception ex)
        {
            return new OrchestratorResult(false, ex.Message);
        }
    }

    public async Task<ReadinessResult> CheckServerReadinessAsync(string host, int port, string username, string? privateKey, string? password, string? expectedFingerprint, CancellationToken cancellationToken)
    {
        try
        {
            var pgReady = await _sshRunner.RunCommandAsync(host, port, username, privateKey, password, "pg_isready -h localhost 2>/dev/null || echo 'NOT_READY'", expectedFingerprint, cancellationToken);
            var isReady = pgReady.StdOut.Contains("accepting connections");

            var dataDir = await _sshRunner.RunCommandAsync(host, port, username, privateKey, password, "psql -U postgres -c \"SHOW data_directory;\" -tA 2>/dev/null || echo 'PSQL_FAILED'", expectedFingerprint, cancellationToken);

            string? newFingerprint = string.IsNullOrEmpty(expectedFingerprint) ? dataDir.Fingerprint : null;
            return new ReadinessResult(isReady && !dataDir.StdOut.Contains("PSQL_FAILED"), dataDir.StdOut.Contains("PSQL_FAILED") ? null : dataDir.StdOut, newFingerprint);
        }
        catch
        {
            return new ReadinessResult(false);
        }
    }

    public string GenerateWalgConfigSnippet(Server server, StorageConfig storageConfig, string pgDataPath)
    {
        if (WalGStoragePaths.IsLocal(storageConfig))
        {
            var filePrefix = WalGStoragePaths.FilePrefix(storageConfig.Prefix, "DATABASE");
            return $"# Shell:\nexport WALG_FILE_PREFIX=\"{filePrefix}\"\n\n# SQL:\nALTER SYSTEM SET archive_command = '/usr/local/bin/wal-g wal-push %p';";
        }

        if (WalGStorageEnvironment.IsNonS3Remote(storageConfig))
        {
            var names = storageConfig.Provider == StorageProvider.Azure
                ? $"export WALG_AZ_PREFIX=\"azure://{storageConfig.Bucket}/DATABASE\"\nexport AZURE_STORAGE_ACCOUNT=\"<ACCOUNT>\"\nexport AZURE_STORAGE_ACCESS_KEY=\"<ACCOUNT_KEY>\""
                : $"export WALG_SSH_PREFIX=\"ssh://<HOST>/{(storageConfig.Bucket ?? "").Trim('/')}/DATABASE\"\nexport SSH_PORT=\"22\"\nexport SSH_USERNAME=\"<USER>\"\nexport SSH_PASSWORD=\"<PASSWORD>\"";
            return $"# Shell:\n{names}\n\n# SQL:\nALTER SYSTEM SET archive_command = '/usr/local/bin/wal-g wal-push %p';";
        }

        var s3Prefix = WalGStoragePaths.S3Prefix(storageConfig.Bucket, storageConfig.Prefix, string.Empty).TrimEnd('/');

        var envVars = $@"export WALG_S3_PREFIX=""{s3Prefix}""
export AWS_ACCESS_KEY_ID=""<ACCESS_KEY_SECRET>""
export AWS_SECRET_ACCESS_KEY=""<SECRET_KEY_SECRET>""
export AWS_REGION=""{storageConfig.Region ?? "auto"}""
export AWS_ENDPOINT=""{storageConfig.Endpoint}""
export AWS_S3_FORCE_PATH_STYLE=""true""";

        return $"# Shell:\n{envVars}\n\n# SQL:\nALTER SYSTEM SET archive_command = '/usr/local/bin/wal-g wal-push %p';";
    }

    public async Task<OrchestratorResult> VerifyArchiveCommandAsync(Server server, StorageConfig storageConfig, CancellationToken cancellationToken)
    {
        try
        {
            var switchWal = await _sshRunner.RunCommandAsync(server.Host, server.SshPort, server.SshUser, null, null, "psql -U postgres -c \"SELECT pg_switch_wal();\" -tA 2>/dev/null || echo 'PSQL_FAILED'", server.HostKeyFingerprint, cancellationToken);
            if (switchWal.Code != 0 || string.IsNullOrWhiteSpace(switchWal.StdOut) || switchWal.StdOut.Contains("PSQL_FAILED"))
            {
                return new OrchestratorResult(false, "Could not force WAL switch");
            }

            string? newFingerprint = string.IsNullOrEmpty(server.HostKeyFingerprint) ? switchWal.Fingerprint : null;
            return new OrchestratorResult(true, null, null, null, "success", "Archive verified", newFingerprint);
        }
        catch (Exception ex)
        {
            return new OrchestratorResult(false, ex.Message);
        }
    }

    public async Task<DatabaseSchemaResult> GetDatabaseSchemaAsync(DatabaseInstance database, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await EnsureDockerDatabaseIsRunningAsync(database, cancellationToken);
        string connectionString;
        try { connectionString = BuildConnectionString(database, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return new DatabaseSchemaResult(false, DunckOps.Application.Common.Helpers.LocalizedText.Select("Conexão inválida. Verifique credenciais e opções TLS.", "Invalid connection. Check credentials and TLS options."), null); }

        if (database.Engine == DatabaseEngine.Mongodb)
        {
            return await GetMongoDbSchemaAsync(database, connectionString, cancellationToken);
        }
        if (database.Engine == DatabaseEngine.Cassandra)
            return await CassandraDataStudio.GetSchemaAsync(database, connectionString, cancellationToken);

        try
        {
            await using var connection = CreateConnection(database, connectionString);
            await connection.OpenAsync(cancellationToken);

            var tables = new List<DatabaseSchemaTable>();

            if (database.Engine == DatabaseEngine.Mysql || database.Engine == DatabaseEngine.Mariadb)
            {
                var query = @"
                    SELECT table_schema, table_name, table_type
                    FROM information_schema.tables
                    WHERE table_schema = DATABASE()
                    ORDER BY table_name";

                await using var cmd = connection.CreateCommand();
                cmd.CommandText = query;
                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);

                while (await reader.ReadAsync(cancellationToken))
                {
                    tables.Add(new DatabaseSchemaTable(
                        reader.GetString(0),
                        reader.GetString(1),
                        reader.GetString(2),
                        new List<DatabaseSchemaColumn>()
                    ));
                }
                await reader.CloseAsync();

                foreach (var table in tables)
                {
                    await using var colCmd = connection.CreateCommand();
                    colCmd.CommandText = @"
                        SELECT
                            COLUMN_NAME,
                            COLUMN_TYPE,
                            CASE WHEN IS_NULLABLE = 'YES' THEN 1 ELSE 0 END,
                            COLUMN_DEFAULT,
                            CASE WHEN COLUMN_KEY = 'PRI' THEN 1 ELSE 0 END
                        FROM information_schema.columns
                        WHERE table_schema = @schema AND table_name = @name
                        ORDER BY ORDINAL_POSITION";
                    AddParameter(colCmd, "@schema", table.Schema);
                    AddParameter(colCmd, "@name", table.Name);

                    await using var colReader = await colCmd.ExecuteReaderAsync(cancellationToken);
                    while (await colReader.ReadAsync(cancellationToken))
                    {
                        table.Columns.Add(new DatabaseSchemaColumn(
                            colReader.GetString(0),
                            colReader.GetString(1),
                            Convert.ToInt32(colReader.GetValue(2)) == 1,
                            colReader.IsDBNull(3) ? null : colReader.GetValue(3).ToString(),
                            Convert.ToInt32(colReader.GetValue(4)) == 1
                        ));
                    }
                }
            }
            else
            {
                var query = @"
                    SELECT table_schema, table_name, table_type
                    FROM information_schema.tables
                    WHERE table_schema NOT IN ('pg_catalog', 'information_schema')
                    ORDER BY table_schema, table_name";

                await using var cmd = connection.CreateCommand();
                cmd.CommandText = query;
                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);

                while (await reader.ReadAsync(cancellationToken))
                {
                    tables.Add(new DatabaseSchemaTable(
                        reader.GetString(0),
                        reader.GetString(1),
                        reader.GetString(2),
                        new List<DatabaseSchemaColumn>()
                    ));
                }

                await reader.CloseAsync();

                foreach (var table in tables)
                {
                    await using var colCmd = connection.CreateCommand();
                    colCmd.CommandText = @"
                        SELECT
                            a.attname,
                            format_type(a.atttypid, a.atttypmod),
                            NOT a.attnotnull,
                            pg_get_expr(ad.adbin, ad.adrelid),
                            EXISTS (
                                SELECT 1
                                FROM pg_index i
                                WHERE i.indrelid = a.attrelid
                                  AND i.indisprimary
                                  AND a.attnum = ANY(i.indkey)
                            )
                        FROM pg_attribute a
                        JOIN pg_class cls ON cls.oid = a.attrelid
                        JOIN pg_namespace ns ON ns.oid = cls.relnamespace
                        LEFT JOIN pg_attrdef ad ON ad.adrelid = a.attrelid AND ad.adnum = a.attnum
                        WHERE ns.nspname = @schema
                          AND cls.relname = @name
                          AND a.attnum > 0
                          AND NOT a.attisdropped
                        ORDER BY a.attnum";
                    AddParameter(colCmd, "schema", table.Schema);
                    AddParameter(colCmd, "name", table.Name);

                    await using var colReader = await colCmd.ExecuteReaderAsync(cancellationToken);
                    while (await colReader.ReadAsync(cancellationToken))
                    {
                        table.Columns.Add(new DatabaseSchemaColumn(
                            colReader.GetString(0),
                            colReader.GetString(1),
                            colReader.GetBoolean(2),
                            colReader.IsDBNull(3) ? null : colReader.GetString(3),
                            colReader.GetBoolean(4)
                        ));
                    }
                }
            }

            return new DatabaseSchemaResult(true, null, tables);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            return new DatabaseSchemaResult(false, DunckOps.Application.Common.Helpers.LocalizedText.Select("Schema indisponível. Verifique credenciais, permissões, TLS e certificado.", "Schema unavailable. Check credentials, permissions, TLS and certificate."), null);
        }
    }

    public async Task<SqlExecutionResult> ExecuteSqlAsync(DatabaseInstance database, string query, bool readOnly, CancellationToken cancellationToken, int maxRows = 1000, int timeoutSeconds = 30)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (maxRows is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(maxRows));
        if (readOnly && database.Engine is DatabaseEngine.Mysql or DatabaseEngine.Mariadb)
            query = ReadOnlyQueryGuard.MySql(query, database.DatabaseName!, maxRows);
        await EnsureDockerDatabaseIsRunningAsync(database, cancellationToken);
        string connectionString;
        try { connectionString = BuildConnectionString(database, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return new SqlExecutionResult(false, DunckOps.Application.Common.Helpers.LocalizedText.Select("Conexão inválida. Verifique credenciais e opções TLS.", "Invalid connection. Check credentials and TLS options."), null, 0, null, false); }

        if (database.Engine == DatabaseEngine.Mongodb)
        {
            return await ExecuteMongoQueryAsync(database, connectionString, query, cancellationToken, maxRows);
        }
        // CQL console is read-only in every mode; writes go through the primary-key table editor.
        if (database.Engine == DatabaseEngine.Cassandra)
            return await CassandraDataStudio.QueryAsync(database, connectionString, query, maxRows, cancellationToken);

        var executedQuery = query;

        for (int attempt = 1; attempt <= 5; attempt++)
        {
            try
            {
                await using var connection = CreateConnection(database, connectionString);
                await connection.OpenAsync(cancellationToken);

                if (database.Engine == DatabaseEngine.Mysql || database.Engine == DatabaseEngine.Mariadb)
                {
                    await using var setModeCmd = connection.CreateCommand();
                    setModeCmd.CommandText = "SET sql_mode = CONCAT(@@sql_mode, ',ANSI_QUOTES');";
                    await setModeCmd.ExecuteNonQueryAsync(cancellationToken);
                }

                if (readOnly && database.Engine is DatabaseEngine.Mysql or DatabaseEngine.Mariadb)
                {
                    var table = Regex.Match(executedQuery, @" FROM `(?:[^`]|``)+`\.`(?<table>(?:[^`]|``)+)` LIMIT ");
                    if (table.Success)
                    {
                        await using var check = connection.CreateCommand();
                        check.CommandText = "SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = @schema AND TABLE_NAME = @table AND TABLE_TYPE = 'BASE TABLE'";
                        AddParameter(check, "schema", database.DatabaseName);
                        AddParameter(check, "table", table.Groups["table"].Value.Replace("``", "`"));
                        if (Convert.ToInt32(await check.ExecuteScalarAsync(cancellationToken)) != 1)
                            throw new InvalidOperationException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Somente tabelas locais são permitidas.", "Only local tables are allowed."));
                    }
                }

                await using var transaction = readOnly && (database.Engine is DatabaseEngine.Postgresql or DatabaseEngine.Mysql or DatabaseEngine.Mariadb)
                    ? await connection.BeginTransactionAsync(cancellationToken)
                    : null;

                if (readOnly && transaction != null && database.Engine == DatabaseEngine.Postgresql)
                {
                    await using var readOnlyCmd = connection.CreateCommand();
                    readOnlyCmd.Transaction = transaction;
                    readOnlyCmd.CommandText = "SET TRANSACTION READ ONLY";
                    await readOnlyCmd.ExecuteNonQueryAsync(cancellationToken);
                }

                if (readOnly && database.Engine is DatabaseEngine.Mysql or DatabaseEngine.Mariadb)
                {
                    await using var readOnlyCmd = connection.CreateCommand();
                    readOnlyCmd.Transaction = transaction;
                    readOnlyCmd.CommandText = "START TRANSACTION READ ONLY";
                    await readOnlyCmd.ExecuteNonQueryAsync(cancellationToken);
                }

                var rows = new List<Dictionary<string, object?>>();
                var fields = new List<SqlFieldInfo>();
                var truncated = false;

                await using (var cmd = connection.CreateCommand())
                {
                    cmd.Transaction = transaction;
                    cmd.CommandText = executedQuery;
                    cmd.CommandTimeout = timeoutSeconds;
                    await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);

                    if (reader.FieldCount > 256) throw new InvalidOperationException("Limite de 256 campos excedido.");
                    for (int i = 0; i < reader.FieldCount; i++)
                    {
                        fields.Add(new SqlFieldInfo(reader.GetName(i), reader is NpgsqlDataReader pgReader ? unchecked((int)pgReader.GetPostgresType(i).OID) : 0));
                    }

                    while (await reader.ReadAsync(cancellationToken))
                    {
                        if (rows.Count >= maxRows)
                        {
                            truncated = true;
                            break;
                        }

                        var row = new Dictionary<string, object?>();
                        for (int i = 0; i < reader.FieldCount; i++)
                        {
                            var value = reader.GetValue(i);
                            row[reader.GetName(i)] = value == DBNull.Value ? null : value;
                        }
                        rows.Add(row);
                    }

                    await reader.CloseAsync();
                }

                if (transaction != null)
                {
                    await transaction.CommitAsync(cancellationToken);
                }

                return new SqlExecutionResult(true, null, rows, rows.Count, fields, truncated);
            }
            catch (Exception ex) when (attempt < 5 && IsTransientException(ex))
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[SQL_QUERY_ERROR] {ex.GetType().FullName}: {ex.Message}");
                return new SqlExecutionResult(false, $"Consulta recusada: {ex.Message}", null, 0, null, false);
            }
        }

        return new SqlExecutionResult(false, "Timeout ao conectar ao banco de dados.", null, 0, null, false);
    }

    private static bool IsTransientException(Exception ex)
    {
        for (var current = ex; current != null; current = current.InnerException)
        {
            if (current is System.Net.Sockets.SocketException || current is System.IO.IOException || current is TimeoutException)
                return true;
            if (current.Message.Contains("Resource temporarily unavailable", StringComparison.OrdinalIgnoreCase) ||
                current.Message.Contains("Connection refused", StringComparison.OrdinalIgnoreCase) ||
                current.Message.Contains("Failed to connect", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        if (ex is Npgsql.NpgsqlException nex)
        {
            if (nex.IsTransient) return true;
            if (nex is Npgsql.PostgresException pex)
            {
                if (pex.SqlState is "57P01" or "57P02" or "57P03" or "08000" or "08003" or "08006") return true;
            }
        }
        if (ex is MySqlException myex && myex.IsTransient) return true;
        if (ex is System.IO.IOException || ex is System.Net.Sockets.SocketException || ex is TimeoutException) return true;
        if (ex.Message.Contains("terminating connection", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("Failed to connect", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("Connection refused", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public async Task<TableDataMutationResult> UpdateTableRowAsync(DatabaseInstance database, string schema, string table, Dictionary<string, object?> key, Dictionary<string, object?> changes, CancellationToken cancellationToken)
    {
        if (changes.Count == 0) return new TableDataMutationResult(true, null, 0);

        if (database.Engine == DatabaseEngine.Mongodb)
        {
            await EnsureDockerDatabaseIsRunningAsync(database, cancellationToken);
            string connectionString = BuildConnectionString(database);
            return await ExecuteMongoUpdateTableRowAsync(database, connectionString, table, key, changes, cancellationToken);
        }
        if (database.Engine == DatabaseEngine.Cassandra)
        {
            await EnsureDockerDatabaseIsRunningAsync(database, cancellationToken);
            return await CassandraDataStudio.UpdateAsync(database, BuildConnectionString(database, cancellationToken), table, key, changes, cancellationToken);
        }

        return await ExecuteTableMutationAsync(database, async (connection, transaction) =>
        {
            var columns = await GetTableColumnsAsync(connection, transaction, database, schema, table, cancellationToken);
            ValidateKey(columns, key);

            var setParts = new List<string>();
            var whereParts = new List<string>();
            await using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            var paramPrefix = "@";

            var index = 0;
            foreach (var change in changes)
            {
                var column = GetColumn(columns, change.Key);
                var paramName = $"s{index++}";
                if (database.Engine == DatabaseEngine.Postgresql)
                    setParts.Add($"{QuoteIdentifier(column.Name, database.Engine)} = @{paramName}::{column.PgType}");
                else
                    setParts.Add($"{QuoteIdentifier(column.Name, database.Engine)} = {paramPrefix}{paramName}");

                AddParameter(cmd, paramName, NormalizeDbValue(change.Value));
            }

            index = 0;
            foreach (var keyPart in key)
            {
                var column = GetColumn(columns, keyPart.Key);
                var paramName = $"k{index++}";
                if (database.Engine == DatabaseEngine.Postgresql)
                    whereParts.Add($"{QuoteIdentifier(column.Name, database.Engine)} IS NOT DISTINCT FROM @{paramName}::{column.PgType}");
                else if (database.Engine == DatabaseEngine.Mysql || database.Engine == DatabaseEngine.Mariadb)
                    whereParts.Add($"{QuoteIdentifier(column.Name, database.Engine)} <=> @{paramName}");
                else
                    whereParts.Add($"({QuoteIdentifier(column.Name, database.Engine)} = {paramPrefix}{paramName} OR ({QuoteIdentifier(column.Name, database.Engine)} IS NULL AND {paramPrefix}{paramName} IS NULL))");

                AddParameter(cmd, paramName, NormalizeDbValue(keyPart.Value));
            }

            cmd.CommandText = $"UPDATE {QuoteTable(schema, table, database.Engine)} SET {string.Join(", ", setParts)} WHERE {string.Join(" AND ", whereParts)}";
            var affectedRows = await cmd.ExecuteNonQueryAsync(cancellationToken);
            return affectedRows;
        }, cancellationToken);
    }

    public async Task<TableDataMutationResult> InsertTableRowAsync(DatabaseInstance database, string schema, string table, Dictionary<string, object?> values, CancellationToken cancellationToken)
    {
        if (database.Engine == DatabaseEngine.Mongodb)
        {
            await EnsureDockerDatabaseIsRunningAsync(database, cancellationToken);
            string connectionString = BuildConnectionString(database);
            return await ExecuteMongoInsertTableRowAsync(database, connectionString, table, values, cancellationToken);
        }
        if (database.Engine == DatabaseEngine.Cassandra)
        {
            await EnsureDockerDatabaseIsRunningAsync(database, cancellationToken);
            return await CassandraDataStudio.InsertAsync(database, BuildConnectionString(database, cancellationToken), table, values, cancellationToken);
        }

        return await ExecuteTableMutationAsync(database, async (connection, transaction) =>
        {
            var columns = await GetTableColumnsAsync(connection, transaction, database, schema, table, cancellationToken);
            await using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            var paramPrefix = "@";

            if (values.Count == 0)
            {
                if (database.Engine == DatabaseEngine.Mysql || database.Engine == DatabaseEngine.Mariadb)
                    cmd.CommandText = $"INSERT INTO {QuoteTable(schema, table, database.Engine)} () VALUES ()";
                else
                    cmd.CommandText = $"INSERT INTO {QuoteTable(schema, table, database.Engine)} DEFAULT VALUES";
                return await cmd.ExecuteNonQueryAsync(cancellationToken);
            }

            var columnNames = new List<string>();
            var parameters = new List<string>();
            var index = 0;
            foreach (var value in values)
            {
                var column = GetColumn(columns, value.Key);
                var paramName = $"v{index++}";
                columnNames.Add(QuoteIdentifier(column.Name, database.Engine));
                if (database.Engine == DatabaseEngine.Postgresql)
                    parameters.Add($"@{paramName}::{column.PgType}");
                else
                    parameters.Add($"{paramPrefix}{paramName}");

                AddParameter(cmd, paramName, NormalizeDbValue(value.Value));
            }

            cmd.CommandText = $"INSERT INTO {QuoteTable(schema, table, database.Engine)} ({string.Join(", ", columnNames)}) VALUES ({string.Join(", ", parameters)})";
            return await cmd.ExecuteNonQueryAsync(cancellationToken);
        }, cancellationToken);
    }

    public async Task<TableDataMutationResult> DeleteTableRowAsync(DatabaseInstance database, string schema, string table, Dictionary<string, object?> key, CancellationToken cancellationToken)
    {
        if (database.Engine == DatabaseEngine.Mongodb)
        {
            await EnsureDockerDatabaseIsRunningAsync(database, cancellationToken);
            string connectionString = BuildConnectionString(database);
            return await ExecuteMongoDeleteTableRowAsync(database, connectionString, table, key, cancellationToken);
        }
        if (database.Engine == DatabaseEngine.Cassandra)
        {
            await EnsureDockerDatabaseIsRunningAsync(database, cancellationToken);
            return await CassandraDataStudio.DeleteAsync(database, BuildConnectionString(database, cancellationToken), table, key, cancellationToken);
        }

        return await ExecuteTableMutationAsync(database, async (connection, transaction) =>
        {
            var columns = await GetTableColumnsAsync(connection, transaction, database, schema, table, cancellationToken);
            ValidateKey(columns, key);

            var whereParts = new List<string>();
            await using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            var paramPrefix = "@";
            var index = 0;
            foreach (var keyPart in key)
            {
                var column = GetColumn(columns, keyPart.Key);
                var paramName = $"k{index++}";
                if (database.Engine == DatabaseEngine.Postgresql)
                    whereParts.Add($"{QuoteIdentifier(column.Name, database.Engine)} IS NOT DISTINCT FROM @{paramName}::{column.PgType}");
                else if (database.Engine == DatabaseEngine.Mysql || database.Engine == DatabaseEngine.Mariadb)
                    whereParts.Add($"{QuoteIdentifier(column.Name, database.Engine)} <=> @{paramName}");
                else
                    whereParts.Add($"({QuoteIdentifier(column.Name, database.Engine)} = {paramPrefix}{paramName} OR ({QuoteIdentifier(column.Name, database.Engine)} IS NULL AND {paramPrefix}{paramName} IS NULL))");

                AddParameter(cmd, paramName, NormalizeDbValue(keyPart.Value));
            }

            cmd.CommandText = $"DELETE FROM {QuoteTable(schema, table, database.Engine)} WHERE {string.Join(" AND ", whereParts)}";
            return await cmd.ExecuteNonQueryAsync(cancellationToken);
        }, cancellationToken);
    }

    public async Task<TableDataMutationResult> DuplicateTableRowAsync(DatabaseInstance database, string schema, string table, Dictionary<string, object?> key, CancellationToken cancellationToken)
    {
        if (database.Engine == DatabaseEngine.Mongodb)
        {
            await EnsureDockerDatabaseIsRunningAsync(database, cancellationToken);
            string connectionString = BuildConnectionString(database);
            return await ExecuteMongoDuplicateTableRowAsync(database, connectionString, table, key, cancellationToken);
        }
        if (database.Engine == DatabaseEngine.Cassandra) return CassandraDataStudio.DuplicateNotSupported();

        return await ExecuteTableMutationAsync(database, async (connection, transaction) =>
        {
            var columns = await GetTableColumnsAsync(connection, transaction, database, schema, table, cancellationToken);
            ValidateKey(columns, key);

            var copyColumns = columns.Values.Where(c => !c.IsPrimaryKey).ToList();
            if (copyColumns.Count == 0)
            {
                throw new InvalidOperationException(LocalizedText.Select("Esta tabela não possui colunas duplicáveis além da chave primária.", "This table has no duplicable columns besides the primary key."));
            }

            var whereParts = new List<string>();
            await using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            var paramPrefix = "@";
            var index = 0;
            foreach (var keyPart in key)
            {
                var column = GetColumn(columns, keyPart.Key);
                var paramName = $"k{index++}";
                if (database.Engine == DatabaseEngine.Postgresql)
                    whereParts.Add($"{QuoteIdentifier(column.Name, database.Engine)} IS NOT DISTINCT FROM @{paramName}::{column.PgType}");
                else if (database.Engine == DatabaseEngine.Mysql || database.Engine == DatabaseEngine.Mariadb)
                    whereParts.Add($"{QuoteIdentifier(column.Name, database.Engine)} <=> @{paramName}");
                else
                    whereParts.Add($"({QuoteIdentifier(column.Name, database.Engine)} = {paramPrefix}{paramName} OR ({QuoteIdentifier(column.Name, database.Engine)} IS NULL AND {paramPrefix}{paramName} IS NULL))");

                AddParameter(cmd, paramName, NormalizeDbValue(keyPart.Value));
            }

            var columnList = string.Join(", ", copyColumns.Select(c => QuoteIdentifier(c.Name, database.Engine)));
            cmd.CommandText = $"INSERT INTO {QuoteTable(schema, table, database.Engine)} ({columnList}) SELECT {columnList} FROM {QuoteTable(schema, table, database.Engine)} WHERE {string.Join(" AND ", whereParts)}";
            return await cmd.ExecuteNonQueryAsync(cancellationToken);
        }, cancellationToken);
    }

    private async Task<TableDataMutationResult> ExecuteTableMutationAsync(DatabaseInstance database, Func<DbConnection, DbTransaction?, Task<int>> operation, CancellationToken cancellationToken)
    {
        await EnsureDockerDatabaseIsRunningAsync(database, cancellationToken);
        string connectionString = BuildConnectionString(database);

        try
        {
            await using var connection = CreateConnection(database, connectionString);
            await connection.OpenAsync(cancellationToken);

            if (database.Engine == DatabaseEngine.Mysql || database.Engine == DatabaseEngine.Mariadb)
            {
                await using var setModeCmd = connection.CreateCommand();
                setModeCmd.CommandText = "SET sql_mode = CONCAT(@@sql_mode, ',ANSI_QUOTES');";
                await setModeCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

            var affectedRows = await operation(connection, transaction);
            await transaction.CommitAsync(cancellationToken);

            return new TableDataMutationResult(true, null, affectedRows);
        }
        catch (Exception ex)
        {
            return new TableDataMutationResult(false, ex.Message, 0);
        }
    }

    private async Task<Dictionary<string, TableColumnInfo>> GetTableColumnsAsync(DbConnection connection, DbTransaction? transaction, DatabaseInstance database, string schema, string table, CancellationToken cancellationToken)
    {
        var columns = new Dictionary<string, TableColumnInfo>(StringComparer.OrdinalIgnoreCase);

        if (database.Engine == DatabaseEngine.Mysql || database.Engine == DatabaseEngine.Mariadb)
        {
            await using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = @"
                SELECT COLUMN_NAME, DATA_TYPE, CASE WHEN COLUMN_KEY = 'PRI' THEN 1 ELSE 0 END
                FROM information_schema.columns
                WHERE table_schema = @schema AND table_name = @table
                ORDER BY ORDINAL_POSITION";
            AddParameter(cmd, "@schema", schema);
            AddParameter(cmd, "@table", table);

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var name = reader.GetString(0);
                columns[name] = new TableColumnInfo(name, reader.GetString(1), Convert.ToInt32(reader.GetValue(2)) == 1);
            }
        }
        else
        {
            await using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = @"
                SELECT
                    a.attname,
                    format_type(a.atttypid, a.atttypmod),
                    EXISTS (
                        SELECT 1
                        FROM pg_index i
                        WHERE i.indrelid = a.attrelid
                          AND i.indisprimary
                          AND a.attnum = ANY(i.indkey)
                    )
                FROM pg_attribute a
                JOIN pg_class cls ON cls.oid = a.attrelid
                JOIN pg_namespace ns ON ns.oid = cls.relnamespace
                WHERE ns.nspname = @schema
                  AND cls.relname = @table
                  AND cls.relkind IN ('r', 'p')
                  AND a.attnum > 0
                  AND NOT a.attisdropped
                ORDER BY a.attnum";
            AddParameter(cmd, "schema", schema);
            AddParameter(cmd, "table", table);

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var name = reader.GetString(0);
                columns[name] = new TableColumnInfo(name, reader.GetString(1), reader.GetBoolean(2));
            }
        }

        if (columns.Count == 0)
        {
            throw new InvalidOperationException(LocalizedText.Select("Tabela não encontrada ou sem colunas editáveis.", "Table not found or has no editable columns."));
        }

        return columns;
    }

    private static TableColumnInfo GetColumn(Dictionary<string, TableColumnInfo> columns, string name)
    {
        if (!columns.TryGetValue(name, out var column))
        {
            throw new InvalidOperationException(LocalizedText.Select($"Coluna '{name}' não existe na tabela selecionada.", $"Column '{name}' does not exist in the selected table."));
        }

        return column;
    }

    private static void ValidateKey(Dictionary<string, TableColumnInfo> columns, Dictionary<string, object?> key)
    {
        var primaryKeys = columns.Values.Where(c => c.IsPrimaryKey).Select(c => c.Name).ToList();
        if (primaryKeys.Count == 0)
        {
            throw new InvalidOperationException(LocalizedText.Select("Edição visual exige uma primary key na tabela.", "Visual editing requires a primary key on the table."));
        }

        var missing = primaryKeys.Where(pk => !key.ContainsKey(pk)).ToList();
        if (missing.Count > 0)
        {
            throw new InvalidOperationException(LocalizedText.Select($"Chave primária incompleta. Colunas ausentes: {string.Join(", ", missing)}.", $"Incomplete primary key. Missing columns: {string.Join(", ", missing)}."));
        }
    }

    private static string QuoteIdentifier(string value) => $"\"{value.Replace("\"", "\"\"")}\"";

    private static string QuoteIdentifier(string identifier, DatabaseEngine engine)
    {
        return engine switch
        {
            DatabaseEngine.Mysql or DatabaseEngine.Mariadb => $"`{identifier.Replace("`", "``")}`",
            DatabaseEngine.Postgresql => $"\"{identifier.Replace("\"", "\"\"")}\"",
            _ => throw new NotSupportedException(LocalizedText.Select($"QuoteIdentifier nao suportado para a engine {engine}.", $"QuoteIdentifier is not supported for engine {engine}."))
        };
    }

    private static string QuoteTable(string schema, string table, DatabaseEngine engine)
    {
        if (string.IsNullOrWhiteSpace(schema) || engine == DatabaseEngine.Mysql || engine == DatabaseEngine.Mariadb)
        {
            return QuoteIdentifier(table, engine);
        }
        return $"{QuoteIdentifier(schema, engine)}.{QuoteIdentifier(table, engine)}";
    }

    private static void AddParameter(DbCommand cmd, string name, object? value)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.Value = value ?? DBNull.Value;
        cmd.Parameters.Add(p);
    }

    private DbConnection CreateConnection(DatabaseInstance database, string connectionString)
    {
        return database.Engine switch
        {
            DatabaseEngine.Mysql or DatabaseEngine.Mariadb => new MySqlConnection(connectionString),
            DatabaseEngine.Postgresql => new NpgsqlConnection(connectionString),
            _ => throw new NotSupportedException(LocalizedText.Select($"Conexao direta SQL via DbConnection nao suportada no ControlPlane para a engine {database.Engine}.", $"Direct SQL connection via DbConnection is not supported in the ControlPlane for engine {database.Engine}."))
        };
    }
    private static async Task<List<StoredWalObject>> ListWalObjectsAsync(DunckOps.Infrastructure.Storage.IObjectStore store, string prefix, CancellationToken cancellationToken)
    {
        var files = new List<StoredWalObject>();
        await foreach (var item in store.ListAsync(prefix.TrimEnd('/') + "/", cancellationToken))
            if (item.Key.ToLowerInvariant().Contains("/wal_") && WalSegmentSequence.TryParseObjectKey(item.Key, out _, out _, out _))
                files.Add(new StoredWalObject(item.Key, item.LastModifiedUtc ?? DateTime.MinValue, item.Size, null, item.ETag));
        return files;
    }

    private static string NormalizePrefix(string? prefix)
    {
        return prefix?.Trim().Trim('/') ?? string.Empty;
    }

    private static string JoinPrefix(params string[] parts)
    {
        return string.Join('/', parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim('/')));
    }

    private static string ShellQuote(string value)
    {
        return $"'{value.Replace("'", "'\\''")}'";
    }


    private static object NormalizeDbValue(object? value)
    {
        if (value is null) return DBNull.Value;
        if (value is JsonElement json)
        {
            return json.ValueKind switch
            {
                JsonValueKind.Null => DBNull.Value,
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Number when json.TryGetInt64(out var longValue) => longValue,
                JsonValueKind.Number when json.TryGetDecimal(out var decimalValue) => decimalValue,
                JsonValueKind.String => json.GetString() ?? string.Empty,
                _ => json.GetRawText()
            };
        }

        return value;
    }

    private record TableColumnInfo(string Name, string PgType, bool IsPrimaryKey);

    public Task<BackupPreviewResult> GetBackupPreviewAsync(DatabaseInstance database, CancellationToken cancellationToken)
    {
        var adapter = _engineAdapterRegistry.GetAdapter(database.Engine);
        return Task.FromResult(adapter.GenerateBackupPreview(database));
    }

    public Task<RestorePreviewResult> GetRestorePreviewAsync(DatabaseInstance database, string? restorePoint, string? targetDataDirectory, CancellationToken cancellationToken, string? backupName = null)
    {
        var adapter = _engineAdapterRegistry.GetAdapter(database.Engine);
        return Task.FromResult(adapter.GenerateRestorePreview(database, restorePoint, targetDataDirectory, backupName));
    }

    private string BuildConnectionString(DatabaseInstance database, CancellationToken cancellationToken = default)
    {
        var rawEncrypted = database.ConnectionSecret?.EncryptedValue;
        var raw = !string.IsNullOrEmpty(rawEncrypted) ? _encryptionService.Decrypt(rawEncrypted) : null;

        if (database.Engine == DatabaseEngine.Mongodb)
        {
            return BuildMongoDbConnectionString(database, raw, cancellationToken);
        }
        if (database.Engine == DatabaseEngine.Cassandra) return CassandraCql.ConnectionString(database, raw);

        if (database.Engine == DatabaseEngine.Mysql || database.Engine == DatabaseEngine.Mariadb)
        {
            return BuildMySqlConnectionString(database, raw);
        }



        return BuildPostgreSqlConnectionString(database, raw);
    }


    private static string BuildMySqlConnectionString(DatabaseInstance database, string? raw)
    {
        return QueryConnectionStrings.MySql(database, raw);
    }


    private string BuildPostgreSqlConnectionString(DatabaseInstance database, string? raw)
    {
        var fallbackHost = database.Host;
        var fallbackPort = database.Port;

        if (TryResolveContainerEndpoint(database, out var resolvedFallbackContainerHost))
        {
            fallbackHost = resolvedFallbackContainerHost;
            fallbackPort = 5432;
        }

        var fallback = new NpgsqlConnectionStringBuilder
        {
            Host = fallbackHost,
            Port = fallbackPort,
            Database = string.IsNullOrWhiteSpace(database.DatabaseName) ? "postgres" : database.DatabaseName,
            Username = "postgres",
            Password = database.Provider == DatabaseProvider.Docker || database.Provider == DatabaseProvider.DockerClone
                ? "postgres"
                : string.Empty,
            SslMode = SslMode.Prefer,
            Timeout = 10
        };

        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback.ConnectionString;
        }

        if (Uri.TryCreate(raw, UriKind.Absolute, out var uri) &&
            (uri.Scheme.Equals("postgres", StringComparison.OrdinalIgnoreCase) ||
             uri.Scheme.Equals("postgresql", StringComparison.OrdinalIgnoreCase)))
        {
            var userInfo = uri.UserInfo.Split(':', 2);
            var host = string.IsNullOrWhiteSpace(uri.Host) ? fallback.Host : uri.Host;
            var port = uri.IsDefaultPort ? fallback.Port : uri.Port;

            if ((database.Provider == DatabaseProvider.Docker || database.Provider == DatabaseProvider.DockerClone) && IsLoopbackHost(host))
            {
                var dockerAgentUrl = _configuration["DOCKER_AGENT_URL"] ?? "http://localhost:8080";
                var dockerHost = string.IsNullOrWhiteSpace(_configuration["DOCKER_AGENT_EXTERNAL_HOST"])
                    ? new Uri(dockerAgentUrl).Host
                    : _configuration["DOCKER_AGENT_EXTERNAL_HOST"]!;
                if (!IsLoopbackHost(dockerHost))
                {
                    host = dockerHost;
                }
            }

            if (TryResolveContainerEndpoint(database, out var resolvedUriContainerHost))
            {
                host = resolvedUriContainerHost;
                port = 5432;
            }

            return new NpgsqlConnectionStringBuilder
            {
                Host = host,
                Port = port,
                Database = string.IsNullOrWhiteSpace(uri.AbsolutePath.Trim('/'))
                    ? fallback.Database
                    : Uri.UnescapeDataString(uri.AbsolutePath.Trim('/')),
                Username = userInfo.Length > 0 && !string.IsNullOrWhiteSpace(userInfo[0])
                    ? Uri.UnescapeDataString(userInfo[0])
                    : fallback.Username,
                Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : fallback.Password,
                SslMode = SslMode.Prefer,
                Timeout = 10
            }.ConnectionString;
        }

        try
        {
            var builder = new NpgsqlConnectionStringBuilder(raw);
            if (string.IsNullOrWhiteSpace(builder.Host)) builder.Host = fallback.Host;
            if (builder.Port <= 0) builder.Port = fallback.Port;
            if (string.IsNullOrWhiteSpace(builder.Database)) builder.Database = fallback.Database;
            if (string.IsNullOrWhiteSpace(builder.Username)) builder.Username = fallback.Username;
            if (string.IsNullOrWhiteSpace(builder.Password)) builder.Password = fallback.Password;
            if (builder.Timeout <= 0) builder.Timeout = 10;

            if (TryResolveContainerEndpoint(database, out var resolvedBuilderContainerHost))
            {
                builder.Host = resolvedBuilderContainerHost;
                builder.Port = 5432;
            }

            return builder.ConnectionString;
        }
        catch
        {
            return fallback.ConnectionString;
        }
    }

    private static bool TryResolveContainerEndpoint(DatabaseInstance database, out string containerHost)
    {
        containerHost = string.Empty;
        if ((database.Provider != DatabaseProvider.Docker && database.Provider != DatabaseProvider.DockerClone) ||
            !IsRunningInContainer() ||
            database.Name.Equals("dunckops-postgres-demo", StringComparison.OrdinalIgnoreCase) ||
            database.Name.Equals("operacoes-producao", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var candidate = database.ResolveContainerDnsName();
        try
        {
            if (System.Net.Dns.GetHostAddresses(candidate).Length > 0)
            {
                containerHost = candidate;
                return true;
            }
        }
        catch
        {
            // Container is not on the shared Docker network (e.g. legacy bridge container); fall back to host:port.
        }

        return false;
    }

    private static bool IsRunningInContainer() =>
        string.Equals(System.Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER"), "true", StringComparison.OrdinalIgnoreCase);

    private async Task EnsureDockerDatabaseIsRunningAsync(DatabaseInstance database, CancellationToken cancellationToken)
    {
        if (database.Provider is not (DatabaseProvider.Docker or DatabaseProvider.DockerClone))
        {
            return;
        }

        if (!database.Name.Equals("dunckops-postgres-demo", StringComparison.OrdinalIgnoreCase) && !database.Name.Equals("operacoes-producao", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                await _dockerRunner.StartContainerAsync(database.ResolveContainerName(), cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch
            {
                // Container might be already running or external
            }
        }
    }

    private static bool IsLoopbackHost(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host == "127.0.0.1" || host == "::1";

    public async Task<OrchestratorResult> ApplyBackupPolicySettingsAsync(DatabaseInstance database, BackupPolicy policy, CancellationToken cancellationToken)
    {
        DatabaseEngineSupport.EnsurePostgres(database.Engine);
        try
        {
            int timeoutSeconds = policy.PitrEnabled ? policy.WalIntervalSeconds : 0;

            string archiveCommandQuery;
            if (policy.PitrEnabled && database.StorageConfig != null)
            {
                var storage = database.StorageConfig;
                var isLocal = WalGStoragePaths.IsLocal(storage);
                var filePrefix = WalGStoragePaths.FilePrefix(storage.Prefix, database.Name);
                var s3Prefix = WalGStoragePaths.S3Prefix(storage.Bucket, storage.Prefix, database.Name);

                var accessKeyEncrypted = storage.AccessKeySecret?.EncryptedValue ?? "";
                var secretKeyEncrypted = storage.SecretKeySecret?.EncryptedValue ?? "";
                var accessKey = !isLocal && !string.IsNullOrEmpty(accessKeyEncrypted) ? _encryptionService.Decrypt(accessKeyEncrypted) : "";
                var secretKey = !isLocal && !string.IsNullOrEmpty(secretKeyEncrypted) ? _encryptionService.Decrypt(secretKeyEncrypted) : "";
                var region = storage.Region ?? "auto";
                var endpoint = storage.Endpoint ?? "";
                var encryptionKey = database.BackupEncryptionSecret != null
                    ? _encryptionService.Decrypt(database.BackupEncryptionSecret.EncryptedValue)
                    : null;

                string envCommand;
                if (database.Provider == DunckOps.Domain.Enums.DatabaseProvider.Docker ||
                    database.Provider == DunckOps.Domain.Enums.DatabaseProvider.DockerClone)
                {
                    var walgResult = await EnsureNativeWalGAvailableInContainerAsync(database, cancellationToken);
                    if (!walgResult.Success)
                    {
                        return new OrchestratorResult(false, $"Failed to prepare native WAL-G in PostgreSQL container: {walgResult.Error}");
                    }

                    var wrapperResult = await CreateWalPushWrapperInContainerAsync(
                        database,
                        isLocal ? null : s3Prefix,
                        isLocal ? filePrefix : null,
                        WalGStorageEnvironment.IsNonS3Remote(storage)
                            ? WalGStorageEnvironment.Build(storage, WalGStoragePaths.RelativePrefix(storage.Prefix, database.Name), _encryptionService.Decrypt) : null,
                        accessKey,
                        secretKey,
                        region,
                        endpoint,
                        encryptionKey,
                        cancellationToken);
                    if (!wrapperResult.Success)
                    {
                        return new OrchestratorResult(false, $"Failed to create WAL push wrapper: {wrapperResult.Error}");
                    }

                    envCommand = "/usr/local/bin/wal-push-wrapper.sh %p";
                }
                else if (isLocal)
                {
                    envCommand = $"WALG_FILE_PREFIX=\"{filePrefix}\" ";
                    if (!string.IsNullOrWhiteSpace(encryptionKey))
                    {
                        envCommand += $"WALG_LIBSODIUM_KEY=\"{encryptionKey}\" WALG_LIBSODIUM_KEY_TRANSFORM=\"base64\" ";
                    }

                    envCommand += "/usr/local/bin/wal-g wal-push %p";
                }
                else if (WalGStorageEnvironment.IsNonS3Remote(storage))
                {
                    // Credentials stay out of archive_command text only on Docker databases (wrapper); external servers use the ALTER SYSTEM form, as with S3.
                    envCommand = string.Join(" ", WalGStorageEnvironment.Build(storage, WalGStoragePaths.RelativePrefix(storage.Prefix, database.Name), _encryptionService.Decrypt)
                        .Select(pair => $"{pair.Key}=\"{pair.Value}\"")) + " ";
                    if (!string.IsNullOrWhiteSpace(encryptionKey))
                        envCommand += $"WALG_LIBSODIUM_KEY=\"{encryptionKey}\" WALG_LIBSODIUM_KEY_TRANSFORM=\"base64\" ";
                    envCommand += "/usr/local/bin/wal-g wal-push %p";
                }
                else
                {
                    envCommand = $"WALG_S3_PREFIX=\"{s3Prefix}\" " +
                                     $"AWS_ACCESS_KEY_ID=\"{accessKey}\" " +
                                     $"AWS_SECRET_ACCESS_KEY=\"{secretKey}\" " +
                                     $"AWS_REGION=\"{region}\" " +
                                     $"AWS_ENDPOINT=\"{endpoint}\" " +
                                     $"AWS_S3_FORCE_PATH_STYLE=\"true\" ";

                    if (!string.IsNullOrWhiteSpace(encryptionKey))
                    {
                        envCommand += $"WALG_LIBSODIUM_KEY=\"{encryptionKey}\" WALG_LIBSODIUM_KEY_TRANSFORM=\"base64\" ";
                    }

                    envCommand += "/usr/local/bin/wal-g wal-push %p";
                }

                archiveCommandQuery = $"ALTER SYSTEM SET archive_command = '{envCommand}';";
            }
            else
            {
                archiveCommandQuery = "ALTER SYSTEM SET archive_command = '';";
            }

            if (database.Engine == DunckOps.Domain.Enums.DatabaseEngine.Postgresql)
            {
                bool archiveModeCurrentlyOn = false;
                try
                {
                    var showResult = await ExecuteSqlAsync(database, "SHOW archive_mode;", readOnly: true, cancellationToken);
                    if (showResult.Success && showResult.Rows != null && showResult.Rows.Count > 0)
                    {
                        var mode = showResult.Rows[0].Values.FirstOrDefault()?.ToString();
                        archiveModeCurrentlyOn = string.Equals(mode, "on", StringComparison.OrdinalIgnoreCase) ||
                                                 string.Equals(mode, "always", StringComparison.OrdinalIgnoreCase);
                    }
                }
                catch
                {
                    // Ignore e assume que precisa configurar
                }

                string archiveModeQuery = "";
                bool needsRestart = false;

                if (policy.PitrEnabled && !archiveModeCurrentlyOn)
                {
                    archiveModeQuery = "ALTER SYSTEM SET archive_mode = 'on';";
                    needsRestart = true;
                }
                else if (!policy.PitrEnabled && archiveModeCurrentlyOn)
                {
                    archiveModeQuery = "ALTER SYSTEM SET archive_mode = 'off';";
                    needsRestart = true;
                }

                // PostgreSQL rejects ALTER SYSTEM in the implicit transaction created
                // by a multi-statement request. Dispatch each statement independently.
                var commands = new List<string>();
                if (!string.IsNullOrEmpty(archiveModeQuery)) commands.Add(archiveModeQuery);
                commands.Add(archiveCommandQuery);
                commands.Add($"ALTER SYSTEM SET archive_timeout = {timeoutSeconds};");
                commands.Add("SELECT pg_reload_conf();");
                foreach (var query in commands)
                {
                    var sqlResult = await ExecuteSqlAsync(database, query, readOnly: false, cancellationToken);
                    if (!sqlResult.Success)
                    {
                        return new OrchestratorResult(false, $"Failed to update PostgreSQL archive settings: {sqlResult.Error}");
                    }
                }

                if (needsRestart)
                {
                    string? containerName = (database.Provider == DunckOps.Domain.Enums.DatabaseProvider.Docker ||
                                             database.Provider == DunckOps.Domain.Enums.DatabaseProvider.DockerClone)
                        ? database.Name
                        : null;

                    return new OrchestratorResult(true, null, Status: "needs_restart", Message: "Backup policy settings applied. A restart is required to enable archive_mode.", Logs: containerName);
                }


            }

            return new OrchestratorResult(true, null, Message: "Backup policy settings successfully applied to database configuration.");
        }
        catch (Exception ex)
        {
            return new OrchestratorResult(false, $"Failed to apply settings: {ex.Message}");
        }
    }

    private async Task<OrchestratorResult> EnsureNativeWalGAvailableInContainerAsync(
        DatabaseInstance database,
        CancellationToken cancellationToken)
    {
        if (database.Provider != DunckOps.Domain.Enums.DatabaseProvider.Docker &&
            database.Provider != DunckOps.Domain.Enums.DatabaseProvider.DockerClone)
        {
            return new OrchestratorResult(true, null);
        }

        var containerName = database.ResolveContainerName();
        var checkCommand = new[] { "/bin/sh", "-c", "test -x /usr/local/bin/wal-g && /usr/local/bin/wal-g --version" };
        var checkResult = await _dockerRunner.ExecInContainerAsync(containerName, checkCommand, "root", cancellationToken);
        if (checkResult.Code == 0)
        {
            return new OrchestratorResult(true, null, Logs: checkResult.StdOut, Status: "walg_ready", Message: "WAL-G already available in PostgreSQL container.");
        }

        var walgVersion = _configuration["WALG_VERSION"] ?? "3.0.5";
        var installScript = $$"""
            set -eu

            arch="$(uname -m)"
            case "$arch" in
              x86_64|amd64) walg_asset="wal-g-pg-ubuntu-20.04-amd64" ;;
              aarch64|arm64) walg_asset="wal-g-pg-ubuntu20.04-aarch64" ;;
              *) echo "Unsupported architecture for WAL-G auto-install: $arch" >&2; exit 1 ;;
            esac

            if command -v apk >/dev/null 2>&1; then
              apk add --no-cache ca-certificates curl gcompat
            elif command -v apt-get >/dev/null 2>&1; then
              apt-get update
              DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends ca-certificates curl
              rm -rf /var/lib/apt/lists/*
            else
              echo "Unsupported PostgreSQL image: neither apk nor apt-get is available to install WAL-G dependencies." >&2
              exit 1
            fi

            curl -fsSL -o /usr/local/bin/wal-g "https://github.com/wal-g/wal-g/releases/download/v{{walgVersion}}/${walg_asset}"
            chmod +x /usr/local/bin/wal-g
            /usr/local/bin/wal-g --version
            """;

        var installCommand = new[] { "/bin/sh", "-c", installScript };
        var installResult = await _dockerRunner.ExecInContainerAsync(containerName, installCommand, "root", cancellationToken);
        if (installResult.Code != 0)
        {
            return new OrchestratorResult(
                false,
                $"WAL-G auto-install failed in container '{containerName}'. stdout={installResult.StdOut.Trim()} stderr={installResult.StdErr.Trim()}");
        }

        return new OrchestratorResult(true, null, Logs: installResult.StdOut, Status: "walg_installed", Message: "WAL-G installed automatically in PostgreSQL container.");
    }

    private async Task<OrchestratorResult> CreateWalPushWrapperInContainerAsync(
        DatabaseInstance database,
        string? s3Prefix,
        string? filePrefix,
        IReadOnlyDictionary<string, string>? remoteEnvironment,
        string accessKey,
        string secretKey,
        string region,
        string endpoint,
        string? libsodiumKey,
        CancellationToken cancellationToken)
    {
        if (database.Provider != DunckOps.Domain.Enums.DatabaseProvider.Docker &&
            database.Provider != DunckOps.Domain.Enums.DatabaseProvider.DockerClone)
        {
            return new OrchestratorResult(true, null);
        }

        var containerName = database.ResolveContainerName();
        var postgresDataPath = ResolveDockerPostgresDataPath(database);

        var walgEndpoint = endpoint;
        if (walgEndpoint.Contains("localhost:9002") || walgEndpoint.Contains("127.0.0.1:9002"))
        {
            walgEndpoint = walgEndpoint.Replace("localhost:9002", "minio:9000").Replace("127.0.0.1:9002", "minio:9000");
        }

        var storageExports = remoteEnvironment is not null
            ? string.Concat(remoteEnvironment.Select(pair => $"export {pair.Key}={ShellQuote(pair.Value)}\n"))
            : !string.IsNullOrWhiteSpace(filePrefix)
            ? $"export WALG_FILE_PREFIX={ShellQuote(filePrefix)}\n"
            : $"export WALG_S3_PREFIX={ShellQuote(s3Prefix ?? string.Empty)}\n" +
              $"export AWS_ACCESS_KEY_ID={ShellQuote(accessKey)}\n" +
              $"export AWS_SECRET_ACCESS_KEY={ShellQuote(secretKey)}\n" +
              $"export AWS_REGION={ShellQuote(region)}\n" +
              $"export AWS_ENDPOINT={ShellQuote(walgEndpoint)}\n" +
              $"export AWS_S3_FORCE_PATH_STYLE=\"true\"\n";

        if (!string.IsNullOrWhiteSpace(filePrefix))
        {
            var quotedPrefix = ShellQuote(filePrefix);
            // WAL-G creates 0755 folders (0700 under images built before the wrapper umask): keep the tree readable by the API
            // and worker (uid 1001), which verify archived WAL and base backups.
            var prepCmd = new[]
            {
                "/bin/sh",
                "-c",
                $"mkdir -p {quotedPrefix} && parent=$(dirname {quotedPrefix}) && (chgrp 1001 \"$parent\" 2>/dev/null || true) && (chmod 0775 \"$parent\" 2>/dev/null || true) && (chown postgres:1001 {quotedPrefix} 2>/dev/null || chown postgres:postgres {quotedPrefix}) && chmod 0775 {quotedPrefix} && chmod -R u+rwX,g+rX,o+rX {quotedPrefix}"
            };
            var prepResult = await _dockerRunner.ExecInContainerAsync(containerName, prepCmd, "root", cancellationToken);
            if (prepResult.Code != 0)
            {
                return new OrchestratorResult(false, $"Failed to prepare local backup directory '{filePrefix}': {prepResult.StdErr}");
            }
        }

        var encryptionExports = string.IsNullOrWhiteSpace(libsodiumKey)
            ? string.Empty
            : $"export WALG_LIBSODIUM_KEY={ShellQuote(libsodiumKey)}\n" +
              "export WALG_LIBSODIUM_KEY_TRANSFORM=\"base64\"\n";

        var wrapperScript = $"#!/bin/sh\n" +
            $"WAL_FILE=\"$1\"\n\n" +
            $"DATA_DIRECTORY={ShellQuote(postgresDataPath)}\n\n" +
            $"# Convert relative path to absolute if needed\n" +
            $"if [ \"${{WAL_FILE#/}}\" = \"$WAL_FILE\" ]; then\n" +
            $"    WAL_FILE=\"$DATA_DIRECTORY/${{WAL_FILE}}\"\n" +
            $"fi\n\n" +
            $"# Missing WAL: history files may be absent; other files must not be reported as archived.\n" +
            $"if [ ! -f \"$WAL_FILE\" ]; then\n" +
            $"    case \"$WAL_FILE\" in\n" +
            $"        *.history)\n" +
            $"            echo \"WARNING: WAL history $WAL_FILE not found. Skipping.\"\n" +
            $"            exit 0\n" +
            $"            ;;\n" +
            $"    esac\n" +
            $"    echo \"ERROR: WAL file $WAL_FILE not found.\"\n" +
            $"    exit 1\n" +
            $"fi\n\n" +
            storageExports +
            encryptionExports +
            $"\n# Push directly via native WAL-G inside the PostgreSQL container\n" +
            $"umask 0002\n" +
            $"/usr/local/bin/wal-g wal-push \"$WAL_FILE\"\n\n" +
            $"exit $?\n";

        var createScriptCommand = new[] { "/bin/sh", "-c", $"cat > /usr/local/bin/wal-push-wrapper.sh << 'WALEOF'\n{wrapperScript}WALEOF" };
        var createResult = await _dockerRunner.ExecInContainerAsync(containerName, createScriptCommand, "root", cancellationToken);

        if (createResult.Code != 0)
        {
            return new OrchestratorResult(false, $"Failed to create wrapper script: {createResult.StdErr}");
        }

        var chmodCommand = new[] { "chmod", "+x", "/usr/local/bin/wal-push-wrapper.sh" };
        var chmodResult = await _dockerRunner.ExecInContainerAsync(containerName, chmodCommand, "root", cancellationToken);

        if (chmodResult.Code != 0)
        {
            return new OrchestratorResult(false, $"Failed to set permissions on wrapper script: {chmodResult.StdErr}");
        }

        return new OrchestratorResult(true, null);
    }

    private static string ResolveDockerPostgresDataPath(DatabaseInstance database)
    {
        if (database.Provider is not (DatabaseProvider.Docker or DatabaseProvider.DockerClone))
        {
            return database.Server?.PgDataPath ?? "/var/lib/postgresql/data";
        }

        var majorText = database.Version?.Split('.', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (int.TryParse(majorText, out var major) && major >= 18)
        {
            return $"/var/lib/postgresql/{major}/docker";
        }

        return database.Server?.PgDataPath ?? "/var/lib/postgresql/data";
    }

    public async Task<OrchestratorResult> VerifyPitrWalArchiveAsync(DatabaseInstance database, CancellationToken cancellationToken)
    {
        DatabaseEngineSupport.EnsurePostgres(database.Engine);
        try
        {
            if (database.StorageConfig == null)
            {
                return new OrchestratorResult(false, "Storage configuration is incomplete for PITR verification.");
            }

            var isLocal = WalGStoragePaths.IsLocal(database.StorageConfig);
            if (!isLocal &&
                (database.StorageConfig.AccessKeySecret == null ||
                 database.StorageConfig.SecretKeySecret == null ||
                 string.IsNullOrWhiteSpace(database.StorageConfig.Bucket)))
            {
                return new OrchestratorResult(false, "Storage configuration is incomplete for PITR verification.");
            }

            var runtimeCheck = await ExecuteSqlAsync(
                database,
                "SELECT current_setting('archive_mode') AS archive_mode, current_setting('archive_command') AS archive_command;",
                readOnly: true,
                cancellationToken,
                maxRows: 1);
            if (!runtimeCheck.Success || runtimeCheck.Rows == null || runtimeCheck.Rows.Count == 0)
            {
                return new OrchestratorResult(false, $"Failed to verify PostgreSQL archive_mode before PITR verification: {runtimeCheck.Error}");
            }

            var firstRow = runtimeCheck.Rows[0];
            var archiveModeValue = firstRow.TryGetValue("archive_mode", out var rawMode) ? rawMode?.ToString() : null;
            var archiveCommandValue = firstRow.TryGetValue("archive_command", out var rawCmd) ? rawCmd?.ToString() : null;
            if (!string.Equals(archiveModeValue, "on", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(archiveModeValue, "always", StringComparison.OrdinalIgnoreCase))
            {
                return new OrchestratorResult(false, $"PostgreSQL archive_mode is '{archiveModeValue ?? "off"}', expected 'on'.");
            }

            if (string.IsNullOrWhiteSpace(archiveCommandValue) || archiveCommandValue == "(disabled)")
            {
                return new OrchestratorResult(false, "PostgreSQL archive_command is not configured.");
            }

            using var client = isLocal ? null : DunckOps.Infrastructure.Storage.ObjectStoreFactory.Create(database.StorageConfig, _encryptionService);
            {
                var beforeWalObjects = await ListWalObjectsForDatabaseAsync(database, client, cancellationToken);
                var previousWalCount = beforeWalObjects.Count;
                var previousLatestWalTimestamp = beforeWalObjects.Count > 0
                    ? beforeWalObjects.Max(o => o.LastModified)
                    : DateTime.MinValue;
                var beforeByKey = beforeWalObjects.ToDictionary(
                    o => o.Key,
                    o => (o.LastModified, o.ETag),
                    StringComparer.Ordinal);

                var switchWalResult1 = await ExecuteSqlAsync(
                    database,
                    "SELECT pg_logical_emit_message(false, 'dunckops', 'pitr-storage-verification-1'); SELECT pg_switch_wal();",
                    readOnly: false,
                    cancellationToken);
                if (!switchWalResult1.Success)
                {
                    return new OrchestratorResult(false, $"Failed to force first WAL switch before PITR verification: {switchWalResult1.Error}");
                }

                await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);

                var switchWalResult2 = await ExecuteSqlAsync(
                    database,
                    "SELECT pg_logical_emit_message(false, 'dunckops', 'pitr-storage-verification-2'); SELECT pg_switch_wal();",
                    readOnly: false,
                    cancellationToken);
                if (!switchWalResult2.Success)
                {
                    return new OrchestratorResult(false, $"Failed to force second WAL switch before PITR verification: {switchWalResult2.Error}");
                }

                var requiredWalCount = Math.Max(2, previousWalCount + 2);
                var startedAt = DateTime.UtcNow;
                var timeoutAt = startedAt.AddSeconds(45);
                while (DateTime.UtcNow < timeoutAt)
                {
                    await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
                    var currentWalObjects = await ListWalObjectsForDatabaseAsync(database, client, cancellationToken);
                    var currentLatestWalTimestamp = currentWalObjects.Count > 0
                        ? currentWalObjects.Max(o => o.LastModified)
                        : DateTime.MinValue;

                    var changedOrNewCount = currentWalObjects.Count(o =>
                        !beforeByKey.TryGetValue(o.Key, out var prev) ||
                        o.LastModified > prev.LastModified ||
                        !string.Equals(o.ETag, prev.ETag, StringComparison.Ordinal));

                    var hasNewWal = currentWalObjects.Count >= requiredWalCount ||
                                    (currentWalObjects.Count >= 2 && changedOrNewCount >= 2) ||
                                    (currentWalObjects.Count >= 2 && currentLatestWalTimestamp > previousLatestWalTimestamp && changedOrNewCount >= 1);
                    if (hasNewWal)
                    {
                        return new OrchestratorResult(
                            true,
                            null,
                            Status: "pitr_verified",
                            Message: "WAL archive verified in storage after forced WAL switches.");
                    }
                }

                return new OrchestratorResult(
                    false,
                    "WAL archive was not observed in storage within the verification timeout after forcing pg_switch_wal().");
            }
        }
        catch (Exception ex)
        {
            return new OrchestratorResult(false, $"Failed to verify PITR WAL archive in storage: {ex.Message}");
        }
    }

    private async Task<IReadOnlyList<StoredWalObject>> ListWalObjectsForDatabaseAsync(
        DatabaseInstance database,
        DunckOps.Infrastructure.Storage.IObjectStore? client,
        CancellationToken cancellationToken)
    {
        var storage = database.StorageConfig!;
        if (WalGStoragePaths.IsLocal(storage))
        {
            return LocalWalFileCatalog.List(storage.Prefix, database.Name);
        }

        var databasePrefix = WalGStoragePaths.RelativePrefix(storage.Prefix, database.Name);
        return await ListWalObjectsAsync(client!, databasePrefix, cancellationToken);
    }

    public async Task<OrchestratorResult> RestartDatabaseContainerAsync(DatabaseInstance database, CancellationToken cancellationToken)
    {
        if (database.Provider != DunckOps.Domain.Enums.DatabaseProvider.Docker &&
            database.Provider != DunckOps.Domain.Enums.DatabaseProvider.DockerClone)
        {
            return new OrchestratorResult(false, "Only Docker-based databases can be restarted automatically.");
        }

        try
        {
            await _dockerRunner.RestartContainerAsync(database.ResolveContainerName(), cancellationToken);

            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < deadline)
            {
                var readyResult = await ExecuteSqlAsync(
                    database,
                    "SELECT NOT pg_is_in_recovery();",
                    readOnly: true,
                    cancellationToken,
                    maxRows: 1);
                if (readyResult.Success)
                {
                    return new OrchestratorResult(true, null, Message: "Database container restarted and ready.");
                }

                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            }

            return new OrchestratorResult(false, $"Container '{database.Name}' restarted, but PostgreSQL did not become ready within 30 seconds.");
        }
        catch (Exception ex)
        {
            return new OrchestratorResult(false, $"Failed to restart container '{database.Name}': {ex.Message}");
        }
    }


    private static string BuildMongoDbConnectionString(DatabaseInstance database, string? raw, CancellationToken cancellationToken = default)
    {
        return QueryConnectionStrings.Mongo(database, raw, cancellationToken);
    }

    private async Task<DatabaseSchemaResult> GetMongoDbSchemaAsync(DatabaseInstance database, string connectionString, CancellationToken cancellationToken)
    {
        try
        {
            var client = new MongoClient(connectionString);
            var mongoUrl = MongoUrl.Create(connectionString);
            var dbName = !string.IsNullOrWhiteSpace(database.DatabaseName) ? database.DatabaseName : (!string.IsNullOrWhiteSpace(mongoUrl.DatabaseName) ? mongoUrl.DatabaseName : "testdb");
            var mongoDb = client.GetDatabase(dbName);
            var collectionNamesCursor = await mongoDb.ListCollectionNamesAsync(cancellationToken: cancellationToken);
            var collectionNames = await collectionNamesCursor.ToListAsync(cancellationToken);

            var tables = new List<DatabaseSchemaTable>();
            foreach (var colName in collectionNames.OrderBy(n => n))
            {
                if (colName.StartsWith("system.")) continue;

                var col = mongoDb.GetCollection<BsonDocument>(colName);
                var sampleDoc = await col.Find(Builders<BsonDocument>.Filter.Empty).Limit(1).FirstOrDefaultAsync(cancellationToken);

                var columns = new List<DatabaseSchemaColumn>();
                if (sampleDoc != null)
                {
                    foreach (var elem in sampleDoc.Elements)
                    {
                        var isPk = elem.Name == "_id";
                        var typeName = elem.Value.BsonType.ToString().ToLowerInvariant();
                        columns.Add(new DatabaseSchemaColumn(elem.Name, typeName, !isPk, null, isPk));
                    }
                }
                else
                {
                    columns.Add(new DatabaseSchemaColumn("_id", "objectid", false, null, true));
                }

                tables.Add(new DatabaseSchemaTable(dbName, colName, "COLLECTION", columns));
            }

            return new DatabaseSchemaResult(true, null, tables);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            return new DatabaseSchemaResult(false, DunckOps.Application.Common.Helpers.LocalizedText.Select("Schema indisponível. Verifique credenciais, permissões, TLS e certificado.", "Schema unavailable. Check credentials, permissions, TLS and certificate."), null);
        }
    }

    private async Task<SqlExecutionResult> ExecuteMongoQueryAsync(DatabaseInstance database, string connectionString, string query, CancellationToken cancellationToken, int maxRows)
    {
        try
        {
            var client = new MongoClient(connectionString);
            var mongoUrl = MongoUrl.Create(connectionString);
            var dbName = !string.IsNullOrWhiteSpace(database.DatabaseName) ? database.DatabaseName : (!string.IsNullOrWhiteSpace(mongoUrl.DatabaseName) ? mongoUrl.DatabaseName : "testdb");
            var mongoDb = client.GetDatabase(dbName);

            var trimmed = query.Trim().TrimEnd(';');

            // 1. SHOW TABLES / SHOW COLLECTIONS
            if (trimmed.Equals("SHOW TABLES", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("SHOW COLLECTIONS", StringComparison.OrdinalIgnoreCase))
            {
                using var colCursor = await mongoDb.ListCollectionNamesAsync(cancellationToken: cancellationToken);
                var rows = new List<Dictionary<string, object?>>();
                while (await colCursor.MoveNextAsync(cancellationToken))
                    foreach (var name in colCursor.Current.Where(n => !n.StartsWith("system.")))
                    {
                        if (rows.Count == maxRows) return new SqlExecutionResult(true, null, rows, rows.Count, [new("CollectionName", 0)], true);
                        rows.Add(new() { ["CollectionName"] = name });
                    }
                return new SqlExecutionResult(true, null, rows, rows.Count, [new("CollectionName", 0)], false);
            }

            // 2. SELECT * FROM [schema.]collection [LIMIT N] [OFFSET N]
            var selectMatch = Regex.Match(
                trimmed,
                @"^SELECT\s+(?<fields>\*|COUNT\(\*\))\s+FROM\s+(?:[""`\[]?(?<schema>[a-zA-Z0-9_.-]+)[""`\]]?\.)?[""`\[]?(?<table>[a-zA-Z0-9_.-]+)[""`\]]?(?:\s+LIMIT\s+(?<limit>\d+))?(?:\s+OFFSET\s+(?<offset>\d+))?$",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (selectMatch.Success)
            {
                var tableName = selectMatch.Groups["table"].Value;
                MongoReadOnlyQueryGuard.Collection(tableName);
                if (selectMatch.Groups["schema"].Success && selectMatch.Groups["schema"].Value != dbName) MongoReadOnlyQueryGuard.Reject();
                var isCount = selectMatch.Groups["fields"].Value.Equals("COUNT(*)", StringComparison.OrdinalIgnoreCase);
                var limitVal = selectMatch.Groups["limit"].Success ? int.Parse(selectMatch.Groups["limit"].Value) : maxRows;
                if (limitVal < 1) MongoReadOnlyQueryGuard.Reject();
                if (limitVal > maxRows) limitVal = maxRows;

                var offsetVal = selectMatch.Groups["offset"].Success ? int.Parse(selectMatch.Groups["offset"].Value) : 0;
                if (offsetVal < 0) MongoReadOnlyQueryGuard.Reject();

                var col = mongoDb.GetCollection<BsonDocument>(tableName);
                if (isCount)
                {
                    var count = await col.CountDocumentsAsync(Builders<BsonDocument>.Filter.Empty, new CountOptions { MaxTime = TimeSpan.FromSeconds(30) }, cancellationToken);
                    var countRows = new List<Dictionary<string, object?>> { new() { ["count"] = count } };
                    var countFields = new List<SqlFieldInfo> { new("count", 0) };
                    return new SqlExecutionResult(true, null, countRows, 1, countFields, false);
                }

                var findFluent = col.Find(Builders<BsonDocument>.Filter.Empty, new FindOptions { MaxTime = TimeSpan.FromSeconds(30) });
                if (offsetVal > 0)
                {
                    findFluent = findFluent.Skip(offsetVal);
                }
                var docs = await findFluent.Limit(limitVal).ToListAsync(cancellationToken);

                return FormatBsonDocumentsToSqlResult(docs, limitVal);
            }

            // 3. collection.find() or db.collection.find() with optional chained .skip(), .limit(), .sort()
            var findRegex = new Regex(@"^(?:db\.)?(?<table>[a-zA-Z0-9_.-]+)\.find\s*\((?<filter>.*?)\)(?<chain>(?:\s*\.(?:skip|limit|sort)\s*\([^)]*\))*)\s*;?$", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            var findMatch = findRegex.Match(trimmed);
            if (findMatch.Success)
            {
                var tableName = findMatch.Groups["table"].Value;
                MongoReadOnlyQueryGuard.Collection(tableName);
                var filterStr = findMatch.Groups["filter"].Value.Trim();
                var chain = findMatch.Groups["chain"].Value;

                int skipVal = 0;
                var skipMatch = Regex.Match(chain, @"\.skip\s*\(\s*(\d+)\s*\)", RegexOptions.IgnoreCase);
                if (skipMatch.Success)
                {
                    skipVal = int.Parse(skipMatch.Groups[1].Value);
                    if (skipVal < 0) MongoReadOnlyQueryGuard.Reject();
                }

                int limitVal = maxRows;
                var limitMatch = Regex.Match(chain, @"\.limit\s*\(\s*(\d+)\s*\)", RegexOptions.IgnoreCase);
                if (limitMatch.Success)
                {
                    limitVal = int.Parse(limitMatch.Groups[1].Value);
                    if (limitVal < 1) MongoReadOnlyQueryGuard.Reject();
                    if (limitVal > maxRows) limitVal = maxRows;
                }

                var col = mongoDb.GetCollection<BsonDocument>(tableName);
                var filterDef = Builders<BsonDocument>.Filter.Empty;
                if (!string.IsNullOrWhiteSpace(filterStr) && filterStr != "{}")
                {
                    var filter = BsonDocument.Parse(filterStr);
                    MongoReadOnlyQueryGuard.Document(filter);
                    filterDef = new BsonDocumentFilterDefinition<BsonDocument>(filter);
                }

                var findFluent = col.Find(filterDef, new FindOptions { MaxTime = TimeSpan.FromSeconds(30) });
                if (skipVal > 0)
                {
                    findFluent = findFluent.Skip(skipVal);
                }
                findFluent = findFluent.Limit(limitVal);

                var sortMatch = Regex.Match(chain, @"\.sort\s*\(\s*(?<sort>\{.*?\})\s*\)", RegexOptions.IgnoreCase | RegexOptions.Singleline);
                if (sortMatch.Success && !string.IsNullOrWhiteSpace(sortMatch.Groups["sort"].Value))
                {
                    var sortDoc = BsonDocument.Parse(sortMatch.Groups["sort"].Value);
                    MongoReadOnlyQueryGuard.Document(sortDoc);
                    findFluent = findFluent.Sort(sortDoc);
                }

                var docs = await findFluent.ToListAsync(cancellationToken);
                return FormatBsonDocumentsToSqlResult(docs, limitVal);
            }

            // JSON is data dispatched to typed read APIs, never an arbitrary RunCommand.
            if (trimmed.StartsWith("{") && trimmed.EndsWith("}"))
            {
                var commandDoc = BsonDocument.Parse(trimmed);
                if (commandDoc.ElementCount == 0) MongoReadOnlyQueryGuard.Reject();
                var command = commandDoc.GetElement(0);
                var allowed = command.Name switch
                {
                    "find" => new[] { "find", "filter", "projection", "sort", "skip", "limit" },
                    "aggregate" => new[] { "aggregate", "pipeline", "cursor" },
                    "count" => new[] { "count", "query" },
                    _ => throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Comando MongoDB não permitido.", "MongoDB command not allowed."))
                };
                if (commandDoc.Names.Any(name => !allowed.Contains(name)) || !command.Value.IsString) MongoReadOnlyQueryGuard.Reject();
                MongoReadOnlyQueryGuard.Collection(command.Value.AsString);
                var collection = mongoDb.GetCollection<BsonDocument>(command.Value.AsString);
                var limit = commandDoc.Contains("limit") ? MongoReadOnlyQueryGuard.PositiveLimit(commandDoc["limit"], maxRows) : maxRows;
                if (command.Name == "aggregate")
                {
                    if (!commandDoc.TryGetValue("pipeline", out var pipeline) || !pipeline.IsBsonArray) MongoReadOnlyQueryGuard.Reject();
                    if (commandDoc.Contains("cursor") && (!commandDoc["cursor"].IsBsonDocument || commandDoc["cursor"].AsBsonDocument.ElementCount != 0)) MongoReadOnlyQueryGuard.Reject();
                    var stages = MongoReadOnlyQueryGuard.Pipeline(commandDoc["pipeline"].AsBsonArray, maxRows);
                    var docs = await collection.Aggregate<BsonDocument>(stages, new AggregateOptions { AllowDiskUse = false, MaxTime = TimeSpan.FromSeconds(30) }).ToListAsync(cancellationToken);
                    return FormatBsonDocumentsToSqlResult(docs, maxRows);
                }
                var filterName = command.Name == "count" ? "query" : "filter";
                var filter = commandDoc.GetValue(filterName, new BsonDocument());
                if (!filter.IsBsonDocument) MongoReadOnlyQueryGuard.Reject();
                MongoReadOnlyQueryGuard.Document(filter);
                if (command.Name == "count")
                {
                    var count = await collection.CountDocumentsAsync(filter.AsBsonDocument, new CountOptions { MaxTime = TimeSpan.FromSeconds(30) }, cancellationToken);
                    return new SqlExecutionResult(true, null, [new() { ["count"] = count }], 1, [new("count", 0)], false);
                }
                var skip = 0;
                if (commandDoc.Contains("skip"))
                {
                    var value = commandDoc["skip"];
                    if (!(value.IsInt32 || value.IsInt64) || value.ToInt64() < 0 || value.ToInt64() > int.MaxValue) MongoReadOnlyQueryGuard.Reject();
                    skip = value.ToInt32();
                }
                var find = collection.Find(filter.AsBsonDocument, new FindOptions { MaxTime = TimeSpan.FromSeconds(30) }).Skip(skip).Limit(limit);
                if (commandDoc.Contains("projection"))
                {
                    MongoReadOnlyQueryGuard.Document(commandDoc["projection"]);
                    find = find.Project<BsonDocument>(commandDoc["projection"].AsBsonDocument);
                }
                if (commandDoc.Contains("sort"))
                {
                    MongoReadOnlyQueryGuard.Document(commandDoc["sort"]);
                    find = find.Sort(commandDoc["sort"].AsBsonDocument);
                }
                return FormatBsonDocumentsToSqlResult(await find.ToListAsync(cancellationToken), limit);
            }

            return new SqlExecutionResult(false, $"Sintaxe não reconhecida para MongoDB. Formatos aceitos: 'SELECT * FROM customers LIMIT 100', 'db.customers.find()', ou comandos JSON como '{{ find: \"customers\" }}'.", null, 0, null, false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            var msg = ex.Message.Length > 200 ? ex.Message[..200] : ex.Message;
            return new SqlExecutionResult(false, $"Consulta MongoDB inválida ou indisponível: {msg}", null, 0, null, false);
        }
    }

    private static SqlExecutionResult FormatBsonDocumentsToSqlResult(List<BsonDocument> docs, int limit)
    {
        var rows = new List<Dictionary<string, object?>>();
        var fieldNames = new HashSet<string>();

        fieldNames.Add("_id");

        foreach (var doc in docs)
        {
            foreach (var elem in doc.Elements)
            {
                fieldNames.Add(elem.Name);
                if (fieldNames.Count > 256) throw new InvalidOperationException("Limite de 256 campos excedido.");
            }
        }

        foreach (var doc in docs)
        {
            var row = new Dictionary<string, object?>();
            foreach (var field in fieldNames)
            {
                if (doc.Contains(field))
                {
                    row[field] = ConvertBsonValueToNet(doc[field]);
                }
                else
                {
                    row[field] = null;
                }
            }
            rows.Add(row);
        }

        var fields = fieldNames.Select(name => new SqlFieldInfo(name, 0)).ToList();
        return new SqlExecutionResult(true, null, rows, rows.Count, fields, rows.Count >= limit);
    }

    private static Dictionary<string, object?> ConvertBsonDocToRow(BsonDocument doc)
    {
        var row = new Dictionary<string, object?>();
        foreach (var elem in doc.Elements)
        {
            row[elem.Name] = ConvertBsonValueToNet(elem.Value);
        }
        return row;
    }

    private static object? ConvertBsonValueToNet(BsonValue val)
    {
        if (val == null || val.IsBsonNull) return null;
        if (val.IsObjectId) return val.AsObjectId.ToString();
        if (val.IsString) return val.AsString;
        if (val.IsInt32) return val.AsInt32;
        if (val.IsInt64) return val.AsInt64;
        if (val.IsDouble) return val.AsDouble;
        if (val.IsDecimal128) return val.AsDecimal128.ToString();
        if (val.IsBoolean) return val.AsBoolean;
        if (val.IsValidDateTime) return val.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        if (val.IsBsonDocument || val.IsBsonArray) return val.ToJson(new JsonWriterSettings { Indent = false });
        return val.ToString();
    }

    private static FilterDefinition<BsonDocument> BuildMongoFilterFromKey(Dictionary<string, object?> key)
    {
        var filters = new List<FilterDefinition<BsonDocument>>();
        foreach (var kv in key)
        {
            var isId = kv.Key == "_id";
            var bsonVal = ConvertNetToBsonValue(kv.Value, isId);
            filters.Add(Builders<BsonDocument>.Filter.Eq(kv.Key, bsonVal));
        }
        return filters.Count == 1 ? filters[0] : Builders<BsonDocument>.Filter.And(filters);
    }

    private static BsonValue ConvertNetToBsonValue(object? value, bool isId = false)
    {
        if (value == null) return BsonNull.Value;
        if (isId && value is string strId && ObjectId.TryParse(strId, out var oid))
        {
            return oid;
        }
        if (value is System.Text.Json.JsonElement je)
        {
            switch (je.ValueKind)
            {
                case System.Text.Json.JsonValueKind.String:
                    var s = je.GetString()!;
                    if (isId && ObjectId.TryParse(s, out var jeOid)) return jeOid;
                    return s;
                case System.Text.Json.JsonValueKind.Number:
                    if (je.TryGetInt64(out var l)) return l;
                    if (je.TryGetDouble(out var d)) return d;
                    break;
                case System.Text.Json.JsonValueKind.True: return true;
                case System.Text.Json.JsonValueKind.False: return false;
                case System.Text.Json.JsonValueKind.Null: return BsonNull.Value;
                default:
                    try { return BsonDocument.Parse(je.GetRawText()); } catch { return je.GetRawText(); }
            }
        }
        if (value is string str)
        {
            if (str.TrimStart().StartsWith("{") && str.TrimEnd().EndsWith("}"))
            {
                try { return BsonDocument.Parse(str); } catch { }
            }
            if (str.TrimStart().StartsWith("[") && str.TrimEnd().EndsWith("]"))
            {
                try { return BsonArray.Create(BsonSerializer.Deserialize<BsonArray>(str)); } catch { }
            }
            return str;
        }
        return BsonValue.Create(value);
    }

    private async Task<TableDataMutationResult> ExecuteMongoUpdateTableRowAsync(DatabaseInstance database, string connectionString, string table, Dictionary<string, object?> key, Dictionary<string, object?> changes, CancellationToken cancellationToken)
    {
        try
        {
            var client = new MongoClient(connectionString);
            var mongoUrl = MongoUrl.Create(connectionString);
            var dbName = !string.IsNullOrWhiteSpace(database.DatabaseName) ? database.DatabaseName : (!string.IsNullOrWhiteSpace(mongoUrl.DatabaseName) ? mongoUrl.DatabaseName : "testdb");
            var mongoDb = client.GetDatabase(dbName);
            var col = mongoDb.GetCollection<BsonDocument>(table);

            var filter = BuildMongoFilterFromKey(key);
            var updateDefs = new List<UpdateDefinition<BsonDocument>>();
            foreach (var kv in changes)
            {
                var bsonVal = ConvertNetToBsonValue(kv.Value);
                updateDefs.Add(Builders<BsonDocument>.Update.Set(kv.Key, bsonVal));
            }

            var updateCombined = Builders<BsonDocument>.Update.Combine(updateDefs);
            var result = await col.UpdateOneAsync(filter, updateCombined, cancellationToken: cancellationToken);
            return new TableDataMutationResult(true, null, (int)result.ModifiedCount);
        }
        catch (Exception ex)
        {
            return new TableDataMutationResult(false, ex.Message, 0);
        }
    }

    private async Task<TableDataMutationResult> ExecuteMongoInsertTableRowAsync(DatabaseInstance database, string connectionString, string table, Dictionary<string, object?> values, CancellationToken cancellationToken)
    {
        try
        {
            var client = new MongoClient(connectionString);
            var mongoUrl = MongoUrl.Create(connectionString);
            var dbName = !string.IsNullOrWhiteSpace(database.DatabaseName) ? database.DatabaseName : (!string.IsNullOrWhiteSpace(mongoUrl.DatabaseName) ? mongoUrl.DatabaseName : "testdb");
            var mongoDb = client.GetDatabase(dbName);
            var col = mongoDb.GetCollection<BsonDocument>(table);

            var doc = new BsonDocument();
            foreach (var kv in values)
            {
                doc[kv.Key] = ConvertNetToBsonValue(kv.Value, isId: kv.Key == "_id");
            }

            if (!doc.Contains("_id"))
            {
                doc["_id"] = ObjectId.GenerateNewId();
            }

            await col.InsertOneAsync(doc, cancellationToken: cancellationToken);
            return new TableDataMutationResult(true, null, 1);
        }
        catch (Exception ex)
        {
            return new TableDataMutationResult(false, ex.Message, 0);
        }
    }

    private async Task<TableDataMutationResult> ExecuteMongoDeleteTableRowAsync(DatabaseInstance database, string connectionString, string table, Dictionary<string, object?> key, CancellationToken cancellationToken)
    {
        try
        {
            var client = new MongoClient(connectionString);
            var mongoUrl = MongoUrl.Create(connectionString);
            var dbName = !string.IsNullOrWhiteSpace(database.DatabaseName) ? database.DatabaseName : (!string.IsNullOrWhiteSpace(mongoUrl.DatabaseName) ? mongoUrl.DatabaseName : "testdb");
            var mongoDb = client.GetDatabase(dbName);
            var col = mongoDb.GetCollection<BsonDocument>(table);

            var filter = BuildMongoFilterFromKey(key);
            var result = await col.DeleteOneAsync(filter, cancellationToken: cancellationToken);
            return new TableDataMutationResult(true, null, (int)result.DeletedCount);
        }
        catch (Exception ex)
        {
            return new TableDataMutationResult(false, ex.Message, 0);
        }
    }

    private async Task<TableDataMutationResult> ExecuteMongoDuplicateTableRowAsync(DatabaseInstance database, string connectionString, string table, Dictionary<string, object?> key, CancellationToken cancellationToken)
    {
        try
        {
            var client = new MongoClient(connectionString);
            var mongoUrl = MongoUrl.Create(connectionString);
            var dbName = !string.IsNullOrWhiteSpace(database.DatabaseName) ? database.DatabaseName : (!string.IsNullOrWhiteSpace(mongoUrl.DatabaseName) ? mongoUrl.DatabaseName : "testdb");
            var mongoDb = client.GetDatabase(dbName);
            var col = mongoDb.GetCollection<BsonDocument>(table);

            var filter = BuildMongoFilterFromKey(key);
            var originalDoc = await col.Find(filter).FirstOrDefaultAsync(cancellationToken);
            if (originalDoc == null) return new TableDataMutationResult(false, "Documento original não encontrado.", 0);

            var copyDoc = originalDoc.DeepClone().AsBsonDocument;
            copyDoc["_id"] = ObjectId.GenerateNewId();
            if (copyDoc.Contains("name") && copyDoc["name"].IsString)
            {
                copyDoc["name"] = copyDoc["name"].AsString + " (Cópia)";
            }

            await col.InsertOneAsync(copyDoc, cancellationToken: cancellationToken);
            return new TableDataMutationResult(true, null, 1);
        }
        catch (Exception ex)
        {
            return new TableDataMutationResult(false, ex.Message, 0);
        }
    }

}
