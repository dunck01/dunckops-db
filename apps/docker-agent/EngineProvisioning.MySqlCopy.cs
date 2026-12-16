using Docker.DotNet;
using Docker.DotNet.Models;
using MySqlConnector;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

internal static partial class EngineProvisioning
{
    private sealed class ProvisioningFailure(string code) : Exception
    {
        public string Code { get; } = code;
        public bool CleanupIncomplete { get; init; }
        // The target may already hold customer data: never remove it automatically; reconcile instead.
        public bool PreserveTarget { get; init; }
    }

    private sealed record CopyProof(string Format, string ExportToolVersion, string ImportToolVersion,
        string DumpSha256, long TransferredBytes, string Encoding, string Collation, int TableCount);

    private sealed class MySqlCopySource : IAsyncDisposable
    {
        public required MySqlConnection Connection { get; init; }
        public required MySqlConnectionStringBuilder Credentials { get; init; }
        public required string Version { get; init; }
        public required string Family { get; init; }
        public required string Encoding { get; init; }
        public required string Collation { get; init; }
        public required string[] Tables { get; init; }
        public required string RuntimeImage { get; init; }
        public ValueTask DisposeAsync() => Connection.DisposeAsync();
    }

    private static string MySqlIdentifier(string value) => "`" + value.Replace("`", "``") + "`";

    private static bool SupportedCollation(string engine, string encoding, string collation)
    {
        var common = new Dictionary<string, string[]>
        {
            ["utf8mb4"] = ["utf8mb4_bin", "utf8mb4_general_ci", "utf8mb4_unicode_ci", "utf8mb4_unicode_520_ci"],
            ["utf8mb3"] = ["utf8mb3_bin", "utf8mb3_general_ci", "utf8mb3_unicode_ci", "utf8mb3_unicode_520_ci"],
            ["utf8"] = ["utf8_bin", "utf8_general_ci", "utf8_unicode_ci", "utf8_unicode_520_ci"],
            ["latin1"] = ["latin1_bin", "latin1_swedish_ci", "latin1_general_ci"],
            ["ascii"] = ["ascii_bin", "ascii_general_ci"], ["binary"] = ["binary"]
        };
        return (common.TryGetValue(encoding, out var collations) && collations.Contains(collation))
            || (encoding == "utf8mb4" && (engine == "mysql"
                ? new[] { "utf8mb4_0900_ai_ci", "utf8mb4_0900_as_ci", "utf8mb4_0900_as_cs", "utf8mb4_0900_bin" }.Contains(collation)
                : new[] { "utf8mb4_uca1400_ai_ci", "utf8mb4_uca1400_as_ci", "utf8mb4_uca1400_as_cs" }.Contains(collation)));
    }

    private static async Task BootstrapMySqlPrincipalAsync(CreateEngineInstanceRequest request,
        string host, int port, string adminPassword, IDockerClient docker, string id, CancellationToken ct)
    {
        var builder = new MySqlConnectionStringBuilder { Server = host, Port = (uint)port, Database = request.DatabaseName,
            UserID = "root", Password = adminPassword, ConnectionTimeout = 3, DefaultCommandTimeout = 10, Pooling = false };
        await using var admin = new MySqlConnection(builder.ConnectionString);
        using var ready = CancellationTokenSource.CreateLinkedTokenSource(ct);
        ready.CancelAfter(TimeSpan.FromMinutes(5));
        while (true)
        {
            ready.Token.ThrowIfCancellationRequested();
            await EnsureTargetRunningAsync(docker, id, ready.Token);
            try { await admin.OpenAsync(ready.Token); break; }
            catch (MySqlException) when (!ready.IsCancellationRequested)
            { await Task.Delay(TimeSpan.FromSeconds(2), ready.Token); }
        }
        await using var command = admin.CreateCommand();
        command.Parameters.AddWithValue("@username", request.Username);
        command.Parameters.AddWithValue("@password", request.Password);
        if (request.Username == "root")
        {
            command.CommandText = "ALTER USER 'root'@'%' IDENTIFIED BY @password";
            await command.ExecuteNonQueryAsync(ct);
            command.CommandText = "ALTER USER 'root'@'localhost' IDENTIFIED BY @password";
            await command.ExecuteNonQueryAsync(ct);
        }
        else
        {
            command.CommandText = "CREATE USER @username IDENTIFIED BY @password";
            await command.ExecuteNonQueryAsync(ct);
            command.CommandText = $"GRANT ALL PRIVILEGES ON {MySqlIdentifier(request.DatabaseName!)}.* TO @username";
            await command.ExecuteNonQueryAsync(ct);
            if (request.Engine.Equals("mariadb", StringComparison.OrdinalIgnoreCase))
            {
                command.CommandText = "GRANT RELOAD, PROCESS, LOCK TABLES, BINLOG MONITOR, SLAVE MONITOR, REPLICATION SLAVE ON *.* TO @username";
                await command.ExecuteNonQueryAsync(ct);
            }
            else
            {
                command.CommandText = "GRANT RELOAD, PROCESS, LOCK TABLES, REPLICATION CLIENT, REPLICATION SLAVE, BACKUP_ADMIN ON *.* TO @username";
                await command.ExecuteNonQueryAsync(ct);
                command.CommandText = "GRANT SHOW DATABASES, CREATE ON *.* TO @username";
                await command.ExecuteNonQueryAsync(ct);
                // XtraBackup 8.4 checks these Performance Schema tables even for standalone servers.
                command.CommandText = "GRANT SELECT ON performance_schema.log_status TO @username";
                await command.ExecuteNonQueryAsync(ct);
                command.CommandText = "GRANT SELECT ON performance_schema.keyring_component_status TO @username";
                await command.ExecuteNonQueryAsync(ct);
                command.CommandText = "GRANT SELECT ON performance_schema.replication_group_members TO @username";
                await command.ExecuteNonQueryAsync(ct);
            }
        }
    }

    private static MySqlConnectionStringBuilder ParseMySqlSource(string value, IConfiguration configuration)
    {
        MySqlConnectionStringBuilder builder;
        if (value.Contains("://", StringComparison.Ordinal))
        {
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("mysql" or "mariadb"))
                throw new ProvisioningFailure("invalid_source_connection");
            var user = uri.UserInfo.Split(':', 2);
            if (user.Length != 2) throw new ProvisioningFailure("source_credentials_required");
            builder = new MySqlConnectionStringBuilder
            {
                Server = uri.Host, Port = (uint)(uri.IsDefaultPort ? 3306 : uri.Port),
                Database = Uri.UnescapeDataString(uri.AbsolutePath.Trim('/')),
                UserID = Uri.UnescapeDataString(user[0]), Password = Uri.UnescapeDataString(user[1])
            };
            foreach (var option in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var pair = option.Split('=', 2);
                if (pair.Length != 2) throw new ProvisioningFailure("invalid_source_tls_options");
                var key = Uri.UnescapeDataString(pair[0]).Replace("_", "").Replace("-", "").ToLowerInvariant();
                if (key != "sslmode") throw new ProvisioningFailure("unsupported_source_connection_option");
                var mode = Uri.UnescapeDataString(pair[1]);
                if (string.Equals(mode, "disabled", StringComparison.OrdinalIgnoreCase)) mode = "None";
                if (!Enum.TryParse<MySqlSslMode>(mode, true, out var parsed) || !Enum.IsDefined(parsed))
                    throw new ProvisioningFailure("invalid_source_tls_options");
                builder.SslMode = parsed;
            }
        }
        else builder = new MySqlConnectionStringBuilder(value);
        if (string.IsNullOrWhiteSpace(builder.Server) || string.IsNullOrWhiteSpace(builder.UserID)
            || !Regex.IsMatch(builder.Database, @"^[a-zA-Z0-9_][a-zA-Z0-9_$-]{0,63}$")
            || builder.Database is "mysql" or "sys" or "information_schema" or "performance_schema")
            throw new ProvisioningFailure("invalid_source_database");
        if (!string.IsNullOrWhiteSpace(builder.SslCa) || !string.IsNullOrWhiteSpace(builder.SslCert)
            || !string.IsNullOrWhiteSpace(builder.SslKey) || !string.IsNullOrWhiteSpace(builder.CertificateFile)
            || builder.ConnectionProtocol != MySqlConnectionProtocol.Sockets)
            throw new ProvisioningFailure("unsupported_source_certificate_or_transport");
        if (builder.Server is "localhost" or "127.0.0.1" or "::1")
            builder.Server = configuration["ENGINE_COPY_SOURCE_LOOPBACK_HOST"]
                ?? (File.Exists("/.dockerenv") ? "host.docker.internal" : builder.Server);
        builder.ConnectionTimeout = 10;
        builder.DefaultCommandTimeout = 30;
        builder.Pooling = false;
        return builder;
    }

    private static async Task<string[]> ReadCopyTablesAsync(MySqlConnection connection, string database, string engine, CancellationToken ct)
    {
        await using var command = new MySqlCommand(
            "SELECT t.TABLE_NAME, t.TABLE_TYPE, t.ENGINE, COALESCE(c.CHARACTER_SET_NAME, SUBSTRING_INDEX(t.TABLE_COLLATION,'_',1)), t.TABLE_COLLATION "
            + "FROM information_schema.TABLES t LEFT JOIN information_schema.COLLATIONS c ON c.COLLATION_NAME=t.TABLE_COLLATION "
            + "WHERE t.TABLE_SCHEMA=@db ORDER BY t.TABLE_NAME", connection);
        command.Parameters.AddWithValue("@db", database);
        var tables = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                if (reader.GetString(1) != "BASE TABLE" || reader.IsDBNull(2) || reader.GetString(2) != "InnoDB")
                    throw new ProvisioningFailure("copy_requires_innodb_base_tables");
                if (reader.IsDBNull(3) || reader.IsDBNull(4) || !SupportedCollation(engine, reader.GetString(3), reader.GetString(4)))
                    throw new ProvisioningFailure("unsupported_table_encoding_or_collation");
                var name = reader.GetString(0);
                if (!Regex.IsMatch(name, @"^[a-zA-Z0-9_][a-zA-Z0-9_$-]{0,63}$") || tables.Count >= 4096)
                    throw new ProvisioningFailure("unsupported_table_identifier_or_count");
                tables.Add(name);
            }
        }
        command.CommandText = "SELECT (SELECT COUNT(*) FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA=@db)"
            + "+(SELECT COUNT(*) FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA=@db)"
            + "+(SELECT COUNT(*) FROM information_schema.EVENTS WHERE EVENT_SCHEMA=@db)"
            + "+(SELECT COUNT(*) FROM information_schema.KEY_COLUMN_USAGE WHERE TABLE_SCHEMA=@db AND REFERENCED_TABLE_SCHEMA<>@db)";
        if (Convert.ToInt64(await command.ExecuteScalarAsync(ct)) != 0)
            throw new ProvisioningFailure("copy_schema_modules_or_cross_database_dependencies_unsupported");
        return tables.ToArray();
    }

    private static async Task<MySqlCopySource> PreflightMySqlCopyAsync(string engine, string connectionString,
        IDockerClient docker, IConfiguration configuration, Dictionary<string, string> labels, string network, CancellationToken ct)
    {
        var credentials = ParseMySqlSource(connectionString, configuration);
        if (engine == "mariadb" && credentials.SslMode == MySqlSslMode.Required)
            throw new ProvisioningFailure("mariadb_cli_required_tls_policy_unsupported_use_verified_tls");
        var connection = new MySqlConnection(credentials.ConnectionString);
        try
        {
            await connection.OpenAsync(ct);
            await using var command = new MySqlCommand("SELECT VERSION(), @@version_comment, DATABASE(), @@character_set_database, @@collation_database", connection);
            string version, comment, encoding, collation;
            await using (var reader = await command.ExecuteReaderAsync(ct))
            {
                if (!await reader.ReadAsync(ct) || reader.GetString(2) != credentials.Database)
                    throw new ProvisioningFailure("source_database_not_authenticated");
                version = reader.GetString(0); comment = reader.GetString(1);
                encoding = reader.GetString(3); collation = reader.GetString(4);
            }
            var nativeMaria = version.Contains("MariaDB", StringComparison.OrdinalIgnoreCase)
                || comment.Contains("MariaDB", StringComparison.OrdinalIgnoreCase);
            if ((engine == "mariadb") != nativeMaria || (!nativeMaria && !comment.Contains("MySQL", StringComparison.OrdinalIgnoreCase)))
                throw new ProvisioningFailure("unsupported_source_family");
            var normalized = version.StartsWith("5.5.5-", StringComparison.Ordinal) ? version[6..] : version;
            var match = Regex.Match(normalized, engine == "mysql" ? @"^(8\.(?:0|4))\.\d+" : @"^((?:10\.11|11\.4))\.\d+");
            if (!match.Success) throw new ProvisioningFailure("unsupported_source_version");
            if (!SupportedCollation(engine, encoding, collation))
                throw new ProvisioningFailure("unsupported_source_encoding_or_collation");
            command.CommandText = "SELECT DISTINCT CHARACTER_SET_NAME, COLLATION_NAME FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=@db AND CHARACTER_SET_NAME IS NOT NULL";
            command.Parameters.AddWithValue("@db", credentials.Database);
            await using (var reader = await command.ExecuteReaderAsync(ct))
                while (await reader.ReadAsync(ct))
                    if (!SupportedCollation(engine, reader.GetString(0), reader.GetString(1)))
                        throw new ProvisioningFailure("unsupported_source_column_encoding_or_collation");

            // Require visibility of all unsupported schema modules, not a silently filtered metadata view.
            command.CommandText = "SHOW GRANTS";
            var privileges = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using (var reader = await command.ExecuteReaderAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                {
                    var grant = reader.GetString(0);
                    var scope = Regex.Match(grant, @"^GRANT (.+) ON (.+) TO ");
                    if (!scope.Success || (scope.Groups[2].Value != "*.*"
                        && scope.Groups[2].Value != MySqlIdentifier(credentials.Database) + ".*")) continue;
                    foreach (var privilege in scope.Groups[1].Value.Split(',')) privileges.Add(privilege.Trim());
                }
            }
            if (!privileges.Contains("ALL PRIVILEGES") && !new[] { "SELECT", "SHOW VIEW", "TRIGGER", "EVENT", "EXECUTE" }.All(privileges.Contains))
                throw new ProvisioningFailure("source_schema_metadata_privileges_required");

            command.CommandText = "SET SESSION TRANSACTION READ ONLY";
            await command.ExecuteNonQueryAsync(ct);
            command.CommandText = "START TRANSACTION WITH CONSISTENT SNAPSHOT";
            await command.ExecuteNonQueryAsync(ct);
            var tables = await ReadCopyTablesAsync(connection, credentials.Database, engine, ct);
            // Shared metadata locks prevent concurrent DDL on exported tables while allowing InnoDB DML.
            foreach (var table in tables)
            {
                command.CommandText = $"SELECT * FROM {MySqlIdentifier(credentials.Database)}.{MySqlIdentifier(table)} LIMIT 0";
                await using (var reader = await command.ExecuteReaderAsync(ct)) { }
                command.CommandText = $"SHOW CREATE TABLE {MySqlIdentifier(credentials.Database)}.{MySqlIdentifier(table)}";
                await using var definition = await command.ExecuteReaderAsync(ct);
                if (!await definition.ReadAsync(ct) || Regex.IsMatch(definition.GetString(1),
                    @"\b(TABLESPACE|DATA\s+DIRECTORY|INDEX\s+DIRECTORY|WITH\s+SYSTEM\s+VERSIONING)\b", RegexOptions.IgnoreCase))
                    throw new ProvisioningFailure("unsupported_native_table_options");
            }
            var guardedTables = await ReadCopyTablesAsync(connection, credentials.Database, engine, ct);
            if (!tables.SequenceEqual(guardedTables))
                throw new ProvisioningFailure("source_schema_changed_during_preflight");
            var family = match.Groups[1].Value;
            var runtime = await ResolveMySqlCopyImageAsync(docker, configuration, engine, family, ct);
            var runtimeHost = credentials.Server is "localhost" or "127.0.0.1" or "::1" ? "host.docker.internal" : credentials.Server;
            if (runtime.Contains("dunckops-engine-copy-runtime"))
            {
                var probe = await RunCopyRuntimeAsync(docker, runtime, labels, network, new
                {
                    phase = "probe", engine, family,
                    source = new { host = runtimeHost, port = credentials.Port, database = credentials.Database,
                        username = credentials.UserID, password = credentials.Password, sslMode = credentials.SslMode.ToString() }
                }, ct);
                if (probe.GetProperty("sourceVersion").GetString() != version
                    || probe.GetProperty("sourceDatabase").GetString() != credentials.Database
                    || probe.GetProperty("encoding").GetString() != encoding || probe.GetProperty("collation").GetString() != collation)
                    throw new ProvisioningFailure("native_cli_source_preflight_mismatch");
            }
            else
            {
                await RunOfficialMySqlProbeAsync(docker, runtime, labels, network, engine, credentials, version, encoding, collation, ct);
            }
            return new MySqlCopySource { Connection = connection, Credentials = credentials, Version = version,
                Family = family, Encoding = encoding, Collation = collation, Tables = tables, RuntimeImage = runtime };
        }
        catch { await connection.DisposeAsync(); throw; }
    }

    private static async Task<string> ResolveMySqlCopyImageAsync(IDockerClient docker, IConfiguration configuration, string engine, string family, CancellationToken ct)
    {
        var custom = CopyRuntimeImage(configuration, engine, family);
        try
        {
            await RuntimeImageCache.EnsureAsync(docker, configuration, custom, ct);
            return custom;
        }
        catch (DockerImageNotFoundException) { }

        var official = $"{engine}:{family}";
        try
        {
            await docker.Images.InspectImageAsync(official, ct);
            return official;
        }
        catch (DockerImageNotFoundException)
        {
            if (AllowImagePull(configuration))
            {
                await docker.Images.CreateImageAsync(new ImagesCreateParameters { FromImage = official }, null, new Progress<JSONMessage>(), ct);
                return official;
            }
            throw new ProvisioningFailure("copy_runtime_image_missing");
        }
    }

    private static async Task RunOfficialMySqlProbeAsync(IDockerClient docker, string image,
        Dictionary<string, string> labels, string network, string engine, MySqlConnectionStringBuilder credentials,
        string version, string encoding, string collation, CancellationToken ct)
    {
        var runtimeHost = credentials.Server is "localhost" or "127.0.0.1" or "::1" ? "host.docker.internal" : credentials.Server;
        var clientTool = engine == "mariadb" ? "mariadb" : "mysql";
        var sslFlags = engine == "mysql" ? credentials.SslMode switch
        {
            MySqlSslMode.None => "--ssl-mode=DISABLED",
            MySqlSslMode.Required => "--ssl-mode=REQUIRED",
            MySqlSslMode.VerifyCA => "--ssl-mode=VERIFY_CA",
            MySqlSslMode.VerifyFull => "--ssl-mode=VERIFY_IDENTITY",
            _ => "--ssl-mode=PREFERRED"
        } : credentials.SslMode switch
        {
            MySqlSslMode.None => "--skip-ssl",
            MySqlSslMode.VerifyCA or MySqlSslMode.VerifyFull => "--ssl=1 --ssl-verify-server-cert=1",
            _ => "--ssl=1"
        };

        var containerName = $"dunckops-probe-{Guid.NewGuid():N}";
        var command = $"set -eu; export MYSQL_PWD=\"$SOURCE_PASSWORD\"; " +
            $"{clientTool} -h \"$SOURCE_HOST\" -P \"$SOURCE_PORT\" -u \"$SOURCE_USER\" {sslFlags} " +
            $"--batch --skip-column-names \"$SOURCE_DATABASE\" -e \"SELECT VERSION(), DATABASE(), @@character_set_database, @@collation_database\"";

        var created = await docker.Containers.CreateContainerAsync(new CreateContainerParameters
        {
            Name = containerName,
            Image = image,
            Entrypoint = ["/bin/sh"],
            Cmd = ["-c", command],
            Env = new List<string>
            {
                $"SOURCE_HOST={runtimeHost}",
                $"SOURCE_PORT={credentials.Port}",
                $"SOURCE_USER={credentials.UserID}",
                $"SOURCE_PASSWORD={credentials.Password}",
                $"SOURCE_DATABASE={credentials.Database}"
            },
            Labels = new Dictionary<string, string>(labels) { ["pitr.role"] = "engine-copy-probe" },
            HostConfig = new HostConfig
            {
                NetworkMode = network,
                AutoRemove = false,
                ExtraHosts = ["host.docker.internal:host-gateway"],
                CapDrop = ["ALL"],
                SecurityOpt = ["no-new-privileges:true"],
                Memory = 256 * 1024 * 1024,
                PidsLimit = 32
            }
        }, ct);

        try
        {
            if (!await docker.Containers.StartContainerAsync(created.ID, new ContainerStartParameters(), ct))
                throw new ProvisioningFailure("copy_runtime_start_failed");

            var wait = await docker.Containers.WaitContainerAsync(created.ID, ct);
            var logs = await docker.Containers.GetContainerLogsAsync(created.ID, false,
                new ContainerLogsParameters { ShowStdout = true, ShowStderr = true }, ct);
            var (stdout, stderr) = await logs.ReadOutputToEndAsync(ct);

            if (wait.StatusCode != 0)
                throw new ProvisioningFailure("native_source_cli_preflight_failed");

            var fields = stdout.Trim().Split('\t');
            if (fields.Length != 4 || fields[1] != credentials.Database || fields[2] != encoding || fields[3] != collation)
                throw new ProvisioningFailure("native_cli_source_preflight_mismatch");
        }
        finally
        {
            try { await docker.Containers.RemoveContainerAsync(created.ID, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, CancellationToken.None); }
            catch { }
        }
    }

    private static async Task<CopyProof> RunOfficialMySqlCopyAsync(
        IDockerClient docker, string image, Dictionary<string, string> labels, string network,
        string engine, string family, string[] tables,
        MySqlConnectionStringBuilder sourceCreds, string targetHost, int targetPort,
        string targetDatabase, string targetUser, string targetPassword,
        string encoding, string collation, CancellationToken ct)
    {
        var sourceHost = sourceCreds.Server is "localhost" or "127.0.0.1" or "::1"
            ? "host.docker.internal" : sourceCreds.Server;

        var dumpTool = engine == "mariadb" ? "mariadb-dump" : "mysqldump";
        var clientTool = engine == "mariadb" ? "mariadb" : "mysql";
        var mysqlSpecificFlags = engine == "mysql" ? "--set-gtid-purged=OFF --column-statistics=0" : "";

        var sourceSslFlags = engine == "mysql" ? sourceCreds.SslMode switch
        {
            MySqlSslMode.None => "--ssl-mode=DISABLED",
            MySqlSslMode.Required => "--ssl-mode=REQUIRED",
            MySqlSslMode.VerifyCA => "--ssl-mode=VERIFY_CA",
            MySqlSslMode.VerifyFull => "--ssl-mode=VERIFY_IDENTITY",
            _ => "--ssl-mode=PREFERRED"
        } : sourceCreds.SslMode switch
        {
            MySqlSslMode.None => "--skip-ssl",
            MySqlSslMode.VerifyCA or MySqlSslMode.VerifyFull => "--ssl=1 --ssl-verify-server-cert=1",
            _ => "--ssl=1"
        };

        var targetSslFlags = engine == "mysql" ? "--ssl-mode=PREFERRED" : "--ssl=1";
        var tablesArg = tables.Length > 0
            ? string.Join(" ", tables.Select(t => $"\"{t}\""))
            : "--no-data";

        var containerName = $"dunckops-{engine}-copy-{Guid.NewGuid():N}";
        var command = "set -eu; umask 077; trap 'rm -f /tmp/export.sql /tmp/export.err /tmp/import.err' EXIT; " +
            $"export_ver=$({dumpTool} --version 2>&1 | head -n1); " +
            $"import_ver=$({clientTool} --version 2>&1 | head -n1); " +
            $"export MYSQL_PWD=\"$SOURCE_PASSWORD\"; " +
            $"{dumpTool} -h \"$SOURCE_HOST\" -P \"$SOURCE_PORT\" -u \"$SOURCE_USER\" {sourceSslFlags} " +
            $"--single-transaction --quick --skip-lock-tables --skip-add-locks --skip-comments --hex-blob " +
            $"--skip-triggers --skip-events --skip-routines --no-tablespaces {mysqlSpecificFlags} " +
            $"\"$SOURCE_DATABASE\" {tablesArg} > /tmp/export.sql 2> /tmp/export.err || {{ cat /tmp/export.err >&2; exit 11; }}; " +
            $"export MYSQL_PWD=\"$TARGET_PASSWORD\"; " +
            $"{clientTool} -h \"$TARGET_HOST\" -P \"$TARGET_PORT\" -u \"$TARGET_USER\" {targetSslFlags} " +
            $"--binary-mode=1 \"$TARGET_DATABASE\" < /tmp/export.sql 2> /tmp/import.err || {{ cat /tmp/import.err >&2; exit 12; }}; " +
            "sha256=$(sha256sum /tmp/export.sql | cut -d' ' -f1); " +
            "size=$(wc -c < /tmp/export.sql | tr -d ' '); " +
            "echo \"{\\\"dumpSha256\\\":\\\"$sha256\\\",\\\"transferredBytes\\\":$size,\\\"exportToolVersion\\\":\\\"$export_ver\\\",\\\"importToolVersion\\\":\\\"$import_ver\\\"}\"";

        var created = await docker.Containers.CreateContainerAsync(new CreateContainerParameters
        {
            Name = containerName,
            Image = image,
            Entrypoint = ["/bin/sh"],
            Cmd = ["-c", command],
            Env = new List<string>
            {
                $"SOURCE_HOST={sourceHost}",
                $"SOURCE_PORT={sourceCreds.Port}",
                $"SOURCE_USER={sourceCreds.UserID}",
                $"SOURCE_PASSWORD={sourceCreds.Password}",
                $"SOURCE_DATABASE={sourceCreds.Database}",
                $"TARGET_HOST={targetHost}",
                $"TARGET_PORT={targetPort}",
                $"TARGET_USER={targetUser}",
                $"TARGET_PASSWORD={targetPassword}",
                $"TARGET_DATABASE={targetDatabase}"
            },
            Labels = new Dictionary<string, string>(labels) { ["pitr.role"] = "engine-copy-client" },
            HostConfig = new HostConfig
            {
                NetworkMode = network,
                AutoRemove = false,
                ExtraHosts = ["host.docker.internal:host-gateway"],
                CapDrop = ["ALL"],
                SecurityOpt = ["no-new-privileges:true"],
                Memory = 512 * 1024 * 1024,
                PidsLimit = 64
            }
        }, ct);

        try
        {
            if (!await docker.Containers.StartContainerAsync(created.ID, new ContainerStartParameters(), ct))
                throw new ProvisioningFailure("copy_runtime_start_failed");

            var wait = await docker.Containers.WaitContainerAsync(created.ID, ct);
            var logs = await docker.Containers.GetContainerLogsAsync(created.ID, false,
                new ContainerLogsParameters { ShowStdout = true, ShowStderr = true }, ct);
            var (stdout, stderr) = await logs.ReadOutputToEndAsync(ct);

            if (wait.StatusCode != 0)
            {
                var code = wait.StatusCode switch
                {
                    11 => "native_export_failed",
                    12 => "native_import_failed",
                    _ => "native_copy_failed"
                };
                throw new ProvisioningFailure(code);
            }

            var jsonLine = stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .LastOrDefault(line => line.TrimStart().StartsWith("{"));
            if (string.IsNullOrWhiteSpace(jsonLine))
                throw new ProvisioningFailure("native_import_proof_invalid");

            using var doc = JsonDocument.Parse(jsonLine);
            var hash = doc.RootElement.GetProperty("dumpSha256").GetString()!;
            var bytes = doc.RootElement.GetProperty("transferredBytes").GetInt64();
            var exportVer = doc.RootElement.GetProperty("exportToolVersion").GetString()!;
            var importVer = doc.RootElement.GetProperty("importToolVersion").GetString()!;

            if (bytes <= 0 || !Regex.IsMatch(hash, "^[a-f0-9]{64}$"))
                throw new ProvisioningFailure("native_import_proof_invalid");

            return new CopyProof("native-sql-single-database-v1", exportVer, importVer, hash, bytes, encoding, collation, tables.Length);
        }
        finally
        {
            try { await docker.Containers.RemoveContainerAsync(created.ID, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, CancellationToken.None); }
            catch { }
        }
    }

    private static async Task<CopyProof> ImportMySqlCopyAsync(MySqlCopySource source, string engine,
        string targetHost, int targetPort, string runtimeHost, string adminPassword, CreateEngineInstanceRequest request, IDockerClient docker,
        Dictionary<string, string> labels, string network, CancellationToken ct)
    {
        var targetCredentials = new MySqlConnectionStringBuilder
        { Server = targetHost, Port = (uint)targetPort, Database = request.DatabaseName!, UserID = "root", Password = adminPassword,
            ConnectionTimeout = 10, DefaultCommandTimeout = 30, Pooling = false };
        await using var target = new MySqlConnection(targetCredentials.ConnectionString);
        await target.OpenAsync(ct);
        await using var command = new MySqlCommand($"ALTER DATABASE {MySqlIdentifier(request.DatabaseName!)} CHARACTER SET {source.Encoding} COLLATE {source.Collation}", target);
        await command.ExecuteNonQueryAsync(ct);
        command.CommandText = "SELECT DEFAULT_CHARACTER_SET_NAME, DEFAULT_COLLATION_NAME FROM information_schema.SCHEMATA WHERE SCHEMA_NAME=@db";
        command.Parameters.AddWithValue("@db", request.DatabaseName);
        await using (var reader = await command.ExecuteReaderAsync(ct))
            if (!await reader.ReadAsync(ct) || reader.GetString(0) != source.Encoding || reader.GetString(1) != source.Collation)
                throw new ProvisioningFailure("target_encoding_or_collation_unverified");
        var sourceHost = source.Credentials.Server is "localhost" or "127.0.0.1" or "::1"
            ? "host.docker.internal" : source.Credentials.Server;

        CopyProof proof;
        if (source.RuntimeImage.Contains("dunckops-engine-copy-runtime"))
        {
            var reply = await RunCopyRuntimeAsync(docker, source.RuntimeImage, labels, network, new
            {
                phase = "copy", engine, family = source.Family, tables = source.Tables,
                source = new { host = sourceHost, port = source.Credentials.Port, database = source.Credentials.Database,
                    username = source.Credentials.UserID, password = source.Credentials.Password, sslMode = source.Credentials.SslMode.ToString() },
                target = new { host = runtimeHost, port = 3306, database = request.DatabaseName,
                    username = request.Username, password = request.Password, sslMode = "Preferred" }
            }, ct);
            var bytes = reply.GetProperty("transferredBytes").GetInt64();
            var hash = reply.GetProperty("dumpSha256").GetString()!;
            if (bytes <= 0 || !Regex.IsMatch(hash, "^[a-f0-9]{64}$"))
                throw new ProvisioningFailure("native_import_proof_invalid");
            proof = new CopyProof(reply.GetProperty("format").GetString()!, reply.GetProperty("exportToolVersion").GetString()!,
                reply.GetProperty("importToolVersion").GetString()!, hash, bytes, source.Encoding, source.Collation, source.Tables.Length);
        }
        else
        {
            proof = await RunOfficialMySqlCopyAsync(docker, source.RuntimeImage, labels, network,
                engine, source.Family, source.Tables, source.Credentials,
                runtimeHost, 3306, request.DatabaseName!, request.Username!, request.Password!,
                source.Encoding, source.Collation, ct);
        }

        var currentSourceTables = await ReadCopyTablesAsync(source.Connection, source.Credentials.Database, engine, ct);
        if (!source.Tables.SequenceEqual(currentSourceTables))
            throw new ProvisioningFailure("source_schema_changed_during_export");
        var targetTables = await ReadCopyTablesAsync(target, request.DatabaseName!, engine, ct);
        if (!source.Tables.SequenceEqual(targetTables))
            throw new ProvisioningFailure("native_import_schema_unverified");
        return proof;
    }

    private static async Task<JsonElement> RunCopyRuntimeAsync(IDockerClient docker, string image,
        Dictionary<string, string> labels, string network, object payload, CancellationToken ct)
    {
        string? id = null;
        try
        {
            var created = await docker.Containers.CreateContainerAsync(new CreateContainerParameters
            {
                Name = "pitr-engine-copy-" + Guid.NewGuid().ToString("N"), Image = image,
                OpenStdin = true, StdinOnce = true, AttachStdin = true, AttachStdout = true, AttachStderr = true,
                Labels = new Dictionary<string, string>(labels) { ["pitr.role"] = "engine-copy-runtime" },
                HostConfig = new HostConfig
                {
                    NetworkMode = network,
                    ReadonlyRootfs = true, CapDrop = ["ALL"], SecurityOpt = ["no-new-privileges:true"],
                    PidsLimit = 64, Memory = 512 * 1024 * 1024, LogConfig = new LogConfig { Type = "none" },
                    ExtraHosts = ["host.docker.internal:host-gateway"],
                    Tmpfs = new Dictionary<string, string> { ["/run/engine-copy"] = "rw,noexec,nosuid,size=16m,mode=0700", ["/tmp"] = "rw,noexec,nosuid,size=16m,mode=1777" }
                }
            }, ct);
            id = created.ID;
            using var transport = new DockerClientConfiguration(docker.Configuration.EndpointBaseUri,
                credentials: new CopyAttachTransport(), defaultHttpRequestHeaders: new Dictionary<string, string> { ["Connection"] = "Upgrade", ["Upgrade"] = "tcp" });
            using var attach = transport.CreateClient();
            using var output = await attach.Containers.AttachContainerAsync(id, false,
                new ContainerAttachParameters { Stream = true, Stdout = true, Stderr = true, Logs = "0" }, ct);
            using (var input = await attach.Containers.AttachContainerAsync(id, false,
                new ContainerAttachParameters { Stream = true, Stdin = true, Logs = "0" }, ct))
            {
                if (!await docker.Containers.StartContainerAsync(id, new ContainerStartParameters(), ct))
                    throw new ProvisioningFailure("copy_runtime_start_failed");
                var data = JsonSerializer.SerializeToUtf8Bytes(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                try
                {
                    await input.WriteAsync(data, 0, data.Length, ct);
                    await input.WriteAsync(new byte[] { 10 }, 0, 1, ct);
                    input.CloseWrite();
                }
                finally { CryptographicOperations.ZeroMemory(data); }
            }
            using var content = new MemoryStream();
            using var diagnostics = new MemoryStream();
            var chunk = new byte[4096];
            var total = 0;
            while (true)
            {
                var read = await output.ReadOutputAsync(chunk, 0, chunk.Length, ct);
                if (read.EOF) break;
                total += read.Count;
                if (total > 16384) throw new ProvisioningFailure("copy_runtime_output_limit");
                if (read.Target == MultiplexedStream.TargetStream.StandardOut) content.Write(chunk, 0, read.Count);
                else diagnostics.Write(chunk, 0, read.Count);
            }
            if ((await docker.Containers.WaitContainerAsync(id, ct)).StatusCode != 0)
            {
                var code = "native_copy_runtime_rejected";
                try
                {
                    using var rejection = JsonDocument.Parse(diagnostics.ToArray());
                    var nativeCode = rejection.RootElement.GetProperty("code").GetString();
                    if (nativeCode is "native_tool_family_mismatch" or "native_source_cli_preflight_failed" or "native_source_preflight_invalid"
                        or "native_export_failed" or "native_import_failed" or "native_copy_failed" or "empty_native_export" or "unsupported_identifier")
                        code = nativeCode;
                }
                catch (JsonException) { }
                throw new ProvisioningFailure(code);
            }
            using var document = JsonDocument.Parse(content.ToArray());
            return document.RootElement.Clone();
        }
        finally
        {
            if (id != null)
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                try { await docker.Containers.RemoveContainerAsync(id, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, cleanup.Token); }
                catch { throw new ProvisioningFailure("copy_runtime_cleanup_failed") { CleanupIncomplete = true }; }
            }
        }
    }

    private sealed class CopyAttachTransport : Credentials
    {
        public override bool IsTlsCredentials() => false;
        public override HttpMessageHandler GetHandler(HttpMessageHandler innerHandler) => new CopyUpgradeHandler(innerHandler);
    }

    private sealed class CopyUpgradeHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = await base.SendAsync(request, ct);
            if (response.StatusCode == System.Net.HttpStatusCode.SwitchingProtocols) response.StatusCode = System.Net.HttpStatusCode.OK;
            return response;
        }
    }
}
