using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Infrastructure.Adapters;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using MySqlConnector;
using Npgsql;

namespace DunckOps.Infrastructure.Services;

public class DatabaseMetricReader : IDatabaseMetricReader
{
    private readonly IEncryptionService _encryptionService;
    private readonly ILogger<DatabaseMetricReader> _logger;

    public DatabaseMetricReader(IEncryptionService encryptionService, ILogger<DatabaseMetricReader> logger)
    {
        _encryptionService = encryptionService;
        _logger = logger;
    }

    public async Task<DatabaseRuntimeMetrics?> CollectPostgreSqlAsync(DatabaseInstance database, CancellationToken cancellationToken)
    {
        var encryptedVal = database.ConnectionSecret?.EncryptedValue;
        var decryptedConnectionString = !string.IsNullOrEmpty(encryptedVal)
            ? _encryptionService.Decrypt(encryptedVal)
            : null;

        if (database.Engine is DatabaseEngine.Mysql or DatabaseEngine.Mariadb)
        {
            var mySqlConnStr = QueryConnectionStrings.MySql(database, decryptedConnectionString);
            await using var mySqlConn = new MySqlConnection(mySqlConnStr);
            await mySqlConn.OpenAsync(cancellationToken);
            await using var cmd = mySqlConn.CreateCommand();
            cmd.CommandText = @"
                SELECT
                    (SELECT COUNT(*) FROM information_schema.PROCESSLIST) AS Connections,
                    COALESCE((SELECT SUM(data_length + index_length) FROM information_schema.TABLES WHERE table_schema = DATABASE()), 0) AS DatabaseSizeBytes,
                    (SELECT COUNT(*) FROM information_schema.PROCESSLIST WHERE COMMAND <> 'Sleep' AND TIME > 60) AS LongRunningTxCount";
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
            if (!await r.ReadAsync(cancellationToken)) return null;
            return new DatabaseRuntimeMetrics(
                Convert.ToInt32(r.GetValue(0)),
                Convert.ToInt64(r.GetValue(1)),
                99.0,
                0,
                Convert.ToInt32(r.GetValue(2)),
                0,
                0,
                0,
                0,
                DateTime.UtcNow);
        }

        if (database.Engine == DatabaseEngine.Cassandra)
        {
            await using var cql = await DunckOps.Infrastructure.Adapters.CassandraCql.ConnectAsync(database, decryptedConnectionString, cancellationToken);
            // Virtual tables (4.1+): client sessions and on-disk size of the authorized keyspace.
            var clients = (await cql.ExecuteAsync(new Cassandra.SimpleStatement("SELECT address FROM system_views.clients"), cancellationToken)).Count();
            long sizeBytes = 0;
            try
            {
                foreach (var row in await cql.ExecuteAsync(new Cassandra.SimpleStatement(
                    "SELECT keyspace_name, mebibytes FROM system_views.disk_usage"), cancellationToken))
                    if (row.GetValue<string>("keyspace_name") == database.DatabaseName)
                        sizeBytes += Convert.ToInt64(row.GetValue<object>("mebibytes")) * 1024 * 1024;
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested) { /* disk_usage unavailable on this build: size stays unknown (0). */ }
            return new DatabaseRuntimeMetrics(clients, sizeBytes, 99.0, 0, 0, 0, 0, 0, 0, DateTime.UtcNow);
        }

        if (database.Engine == DatabaseEngine.Mongodb)
        {
            var mongoConnStr = QueryConnectionStrings.Mongo(database, decryptedConnectionString, cancellationToken);
            var client = new MongoClient(mongoConnStr);
            var mongoUrl = MongoUrl.Create(mongoConnStr);
            var dbName = !string.IsNullOrWhiteSpace(database.DatabaseName)
                ? database.DatabaseName
                : (!string.IsNullOrWhiteSpace(mongoUrl.DatabaseName) ? mongoUrl.DatabaseName : "testdb");
            var mongoDb = client.GetDatabase(dbName);
            var stats = await mongoDb.RunCommandAsync<BsonDocument>(new BsonDocument("dbStats", 1), cancellationToken: cancellationToken);
            long sizeBytes = 0;
            if (stats.TryGetValue("storageSize", out var storageVal) && storageVal.IsNumeric)
                sizeBytes += storageVal.ToInt64();
            else if (stats.TryGetValue("dataSize", out var dataVal) && dataVal.IsNumeric)
                sizeBytes += dataVal.ToInt64();
            return new DatabaseRuntimeMetrics(1, sizeBytes, 99.0, 0, 0, 0, 0, 0, 0, DateTime.UtcNow);
        }

        var connectionString = PostgresConnectionString(database, decryptedConnectionString);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return null;
        }

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                COALESCE((SELECT numbackends FROM pg_stat_database WHERE datname = current_database()), 0)::int as Connections,
                pg_database_size(current_database())::bigint as DatabaseSizeBytes,
                COALESCE((SELECT CASE WHEN blks_hit + blks_read > 0 THEN (blks_hit::float / (blks_hit + blks_read)) * 100 ELSE 0 END FROM pg_stat_database WHERE datname = current_database()), 0)::float as CacheHitRatio,
                COALESCE((SELECT deadlocks FROM pg_stat_database WHERE datname = current_database()), 0)::int as Deadlocks,
                COALESCE((SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND state = 'active' AND (now() - query_start) > interval '1 minute'), 0)::int as LongRunningTxCount,
                COALESCE((SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND state = 'idle in transaction'), 0)::int as IdleInTxCount,
                COALESCE((SELECT temp_bytes FROM pg_stat_database WHERE datname = current_database()), 0)::bigint as TempFilesBytes,
                COALESCE((SELECT archived_count FROM pg_stat_archiver), 0)::int as ArchivedWalCount,
                COALESCE((SELECT failed_count FROM pg_stat_archiver), 0)::int as FailedWalCount,
                (SELECT last_archived_time FROM pg_stat_archiver) as LastArchivedAt,
                -- An idle primary stops archiving with no data at risk. The archive is current when the segment being written
                -- directly follows the last archived one: any real write forces a switch within archive_timeout, and a stuck
                -- archiver then leaves it two segments behind. PostgreSQL 10+; standbys cannot call WAL functions.
                CASE WHEN pg_is_in_recovery() THEN false ELSE COALESCE((
                    SELECT a.last_archived_wal IS NOT NULL
                        AND (a.last_failed_time IS NULL OR a.last_archived_time > a.last_failed_time)
                        AND pg_walfile_name(format('%s/%s', to_hex(floor(l.n / 4294967296)::bigint), to_hex((l.n % 4294967296)::bigint))::pg_lsn) = a.last_archived_wal
                    FROM pg_stat_archiver a,
                        (SELECT pg_wal_lsn_diff(pg_current_wal_lsn(), '0/0') - (pg_walfile_name_offset(pg_current_wal_lsn())).file_offset - 1 AS n) l), false) END as WalArchiveCaughtUp
            """;

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new DatabaseRuntimeMetrics(
            reader.GetInt32(0),
            reader.GetInt64(1),
            reader.GetDouble(2),
            reader.GetInt32(3),
            reader.GetInt32(4),
            reader.GetInt32(5),
            reader.GetInt64(6),
            reader.GetInt32(7),
            reader.GetInt32(8),
            reader.IsDBNull(9) ? null : reader.GetDateTime(9),
            reader.GetBoolean(10)
        );
    }

    public async Task<List<QueryPerformanceMetrics>> CollectQueryPerformanceAsync(DatabaseInstance database, CancellationToken cancellationToken)
    {
        var result = new List<QueryPerformanceMetrics>();
        if (database.Engine != DatabaseEngine.Postgresql)
        {
            return result;
        }

        var encryptedVal = database.ConnectionSecret?.EncryptedValue;
        var decryptedConnectionString = !string.IsNullOrEmpty(encryptedVal)
            ? _encryptionService.Decrypt(encryptedVal)
            : null;

        var connectionString = PostgresConnectionString(database, decryptedConnectionString);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return result;
        }

        try
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);

            // 1. Verificar se pg_stat_statements está instalado
            await using var checkCmd = connection.CreateCommand();
            checkCmd.CommandText = "SELECT EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'pg_stat_statements');";
            var hasExtension = (bool)(await checkCmd.ExecuteScalarAsync(cancellationToken) ?? false);

            if (!hasExtension)
            {
                _logger.LogDebug("pg_stat_statements is not installed for database {DatabaseId}.", database.Id);
                return result;
            }

            // 2. Tentar query moderna (total_exec_time, mean_exec_time, max_exec_time, min_exec_time, stddev_exec_time)
            await using var command = connection.CreateCommand();
            try
            {
                command.CommandText = """
                    SELECT
                        queryid::text,
                        query,
                        calls,
                        total_exec_time,
                        mean_exec_time,
                        max_exec_time,
                        min_exec_time,
                        rows,
                        shared_blks_hit,
                        shared_blks_read,
                        stddev_exec_time
                    FROM pg_stat_statements
                    ORDER BY total_exec_time DESC
                    LIMIT 300;
                    """;

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    result.Add(new QueryPerformanceMetrics(
                        reader.IsDBNull(0) ? "0" : reader.GetString(0),
                        reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                        reader.GetInt64(2),
                        reader.GetDouble(3),
                        reader.GetDouble(4),
                        reader.GetDouble(5),
                        reader.GetDouble(6),
                        reader.GetInt64(7),
                        reader.GetInt64(8),
                        reader.GetInt64(9),
                        reader.GetDouble(10)
                    ));
                }
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedColumn)
            {
                command.CommandText = """
                    SELECT
                        queryid::text,
                        query,
                        calls,
                        total_time,
                        mean_time,
                        max_time,
                        min_time,
                        rows,
                        shared_blks_hit,
                        shared_blks_read,
                        stddev_time
                    FROM pg_stat_statements
                    ORDER BY total_time DESC
                    LIMIT 300;
                    """;

                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    result.Add(new QueryPerformanceMetrics(
                        reader.IsDBNull(0) ? "0" : reader.GetString(0),
                        reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                        reader.GetInt64(2),
                        reader.GetDouble(3),
                        reader.GetDouble(4),
                        reader.GetDouble(5),
                        reader.GetDouble(6),
                        reader.GetInt64(7),
                        reader.GetInt64(8),
                        reader.GetInt64(9),
                        reader.GetDouble(10)
                    ));
                }
            }
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            _logger.LogWarning("Insufficient privilege to read pg_stat_statements for database {DatabaseId}.", database.Id);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to collect pg_stat_statements for database {DatabaseId}.", database.Id);
        }

        // Only the applications' own statements: catalog, backup/WAL and session commands
        // (DunckOps, WAL-G, drivers) are left out.
        return result
            .Where(q => !InternalQueryFilter.IsInternal(q.QueryText))
            .Take(50)
            .ToList();
    }

    private static string? PostgresConnectionString(DunckOps.Domain.Entities.DatabaseInstance database, string? value)
    {
        var normalized = NormalizeConnectionString(value, database.DatabaseName);
        if (string.IsNullOrWhiteSpace(normalized) ||
            DunckOps.Application.Common.Helpers.ProvisionedDatabaseEndpoint.PostgresContainerHost(database) is not { } containerHost)
            return normalized;
        return new NpgsqlConnectionStringBuilder(normalized) { Host = containerHost, Port = 5432 }.ConnectionString;
    }

    private static string? NormalizeConnectionString(string? value, string fallbackDatabaseName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (!value.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) &&
            !value.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            return value;
        }

        var uri = new Uri(value);
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.IsDefaultPort ? 5432 : uri.Port,
            Database = string.IsNullOrWhiteSpace(uri.AbsolutePath.Trim('/'))
                ? fallbackDatabaseName
                : Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')),
            Username = Uri.UnescapeDataString(uri.UserInfo.Split(':')[0])
        };

        if (uri.UserInfo.Contains(':'))
        {
            builder.Password = Uri.UnescapeDataString(uri.UserInfo.Split(':', 2)[1]);
        }

        var query = ParseQuery(uri.Query);
        if (query.TryGetValue("sslmode", out var sslMode) &&
            Enum.TryParse<SslMode>(sslMode.Replace("-", string.Empty), true, out var parsedSslMode))
        {
            builder.SslMode = parsedSslMode;
        }

        return builder.ConnectionString;
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        return query.TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=', 2))
            .Where(parts => parts.Length == 2)
            .ToDictionary(
                parts => Uri.UnescapeDataString(parts[0]),
                parts => Uri.UnescapeDataString(parts[1]),
                StringComparer.OrdinalIgnoreCase);
    }
}
