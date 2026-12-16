using System.Collections;
using System.Text.Json;
using Cassandra;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;

namespace DunckOps.Infrastructure.Adapters;

// Schema browser, read-only CQL and primary-key based row editing for one authorized keyspace.
// Values are bound through CQL fromJson(), so the server applies native type conversion.
internal static class CassandraDataStudio
{
    private sealed record Column(string Name, string Type, string Kind, int Position);

    private static string Unavailable(Exception? error = null) => LocalizedText.Select("Keyspace indisponível. Verifique credenciais, permissões e rede.", "Keyspace unavailable. Check credentials, permissions and network.");

    public static async Task<DatabaseSchemaResult> GetSchemaAsync(DatabaseInstance database, string connectionString, CancellationToken ct)
    {
        try
        {
            await using var cql = await CassandraCql.ConnectAsync(connectionString, database.DatabaseName, ct);
            var tables = (await cql.ExecuteAsync(new SimpleStatement(
                "SELECT table_name FROM system_schema.tables WHERE keyspace_name = ?", database.DatabaseName), ct))
                .Select(row => row.GetValue<string>("table_name")).OrderBy(name => name, StringComparer.Ordinal).ToList();
            var result = new List<DatabaseSchemaTable>();
            foreach (var table in tables)
            {
                var columns = await ColumnsAsync(cql, database.DatabaseName, table, ct);
                result.Add(new DatabaseSchemaTable(database.DatabaseName, table, "TABLE", columns
                    .Select(c => new DatabaseSchemaColumn(c.Name, c.Type, c.Kind == "regular" || c.Kind == "static", null, c.Kind is "partition_key" or "clustering"))
                    .ToList()));
            }
            return new DatabaseSchemaResult(true, null, result);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            return new DatabaseSchemaResult(false, Unavailable(error), null);
        }
    }

    public static async Task<SqlExecutionResult> QueryAsync(DatabaseInstance database, string connectionString, string query, int maxRows, CancellationToken ct)
    {
        CassandraReadOnlyQueryGuard.GuardedQuery guarded;
        try { guarded = CassandraReadOnlyQueryGuard.Guard(query, database.DatabaseName, maxRows); }
        catch (ArgumentException)
        {
            return new SqlExecutionResult(false, LocalizedText.Select(
                "Consulta CQL não permitida. Use um único SELECT sobre uma tabela do keyspace autorizado, sem ALLOW FILTERING. Ex.: SELECT * FROM clientes LIMIT 100",
                "CQL query not allowed. Use a single SELECT on a table of the authorized keyspace, without ALLOW FILTERING. E.g.: SELECT * FROM customers LIMIT 100"),
                null, 0, null, false);
        }
        try
        {
            await using var cql = await CassandraCql.ConnectAsync(connectionString, database.DatabaseName, ct);
            var statement = new SimpleStatement(guarded.Cql).SetPageSize(Math.Min(500, guarded.Limit + guarded.Offset + 1));
            var rowSet = await cql.ExecuteAsync(statement, ct);
            var fields = rowSet.Columns.Select((c, index) => new SqlFieldInfo(c.Name, index)).ToList();
            var rows = new List<Dictionary<string, object?>>();
            var skipped = 0;
            var truncated = false;
            // RowSet pages transparently; stop as soon as the requested window is filled.
            foreach (var row in rowSet)
            {
                ct.ThrowIfCancellationRequested();
                if (skipped < guarded.Offset) { skipped++; continue; }
                if (rows.Count == guarded.Limit) { truncated = guarded.Capped; break; }
                var item = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var column in rowSet.Columns) item[column.Name] = Display(row.GetValue<object>(column.Name));
                rows.Add(item);
            }
            return new SqlExecutionResult(true, null, rows, rows.Count, fields, truncated);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is InvalidQueryException or SyntaxError)
        {
            return new SqlExecutionResult(false, LocalizedText.Select(
                "CQL recusado pelo Cassandra. Confira tabela, colunas e se o filtro usa a chave de partição.",
                "CQL rejected by Cassandra. Check table, columns and whether the filter uses the partition key."), null, 0, null, false);
        }
        catch (Exception error)
        {
            return new SqlExecutionResult(false, Unavailable(error), null, 0, null, false);
        }
    }

    public static Task<TableDataMutationResult> InsertAsync(DatabaseInstance database, string connectionString, string table, Dictionary<string, object?> values, CancellationToken ct) =>
        MutateAsync(database, connectionString, table, async (cql, columns) =>
        {
            if (values.Count == 0) return Fail("Informe ao menos a chave primária completa.", "Provide at least the full primary key.");
            if (values.Keys.Any(k => !columns.ContainsKey(k)) || PrimaryKey(columns).Any(k => !values.ContainsKey(k) || IsNull(values[k])))
                return Fail("Informe todas as colunas da chave primária (partição e clustering) e somente colunas existentes.",
                    "Provide every primary key column (partition and clustering) and only existing columns.");
            var names = values.Keys.ToList();
            // IF NOT EXISTS (lightweight transaction): never overwrites a row created concurrently.
            var cqlText = $"INSERT INTO {Table(database.DatabaseName, table)} ({string.Join(", ", names.Select(CassandraCql.QuoteIdentifier))}) " +
                          $"VALUES ({string.Join(", ", names.Select(_ => "fromJson(?)"))}) IF NOT EXISTS";
            if (!await AppliedAsync(cql, new SimpleStatement(cqlText, names.Select(n => (object)Json(values[n])).ToArray()), ct))
                return Fail("Já existe uma linha com esta chave primária. No Cassandra, INSERT sobrescreveria a linha.",
                    "A row with this primary key already exists. In Cassandra, INSERT would overwrite it.");
            return new TableDataMutationResult(true, null, 1);
        }, ct);

    public static Task<TableDataMutationResult> UpdateAsync(DatabaseInstance database, string connectionString, string table, Dictionary<string, object?> key, Dictionary<string, object?> changes, CancellationToken ct) =>
        MutateAsync(database, connectionString, table, async (cql, columns) =>
        {
            if (!ValidKey(columns, key)) return KeyError();
            if (changes.Keys.Any(k => !columns.TryGetValue(k, out var c) || c.Kind is "partition_key" or "clustering"))
                return Fail("Colunas da chave primária não podem ser alteradas no Cassandra; somente colunas regulares.",
                    "Primary key columns cannot be changed in Cassandra; only regular columns.");
            var set = changes.Keys.ToList();
            var keys = key.Keys.ToList();
            // UPDATE is an upsert in Cassandra; IF EXISTS never recreates a concurrently deleted row.
            var cqlText = $"UPDATE {Table(database.DatabaseName, table)} SET {string.Join(", ", set.Select(c => $"{CassandraCql.QuoteIdentifier(c)} = fromJson(?)"))} " +
                          $"WHERE {string.Join(" AND ", keys.Select(c => $"{CassandraCql.QuoteIdentifier(c)} = fromJson(?)"))} IF EXISTS";
            var parameters = set.Select(c => (object)Json(changes[c])).Concat(keys.Select(c => (object)Json(key[c]))).ToArray();
            return new TableDataMutationResult(true, null, await AppliedAsync(cql, new SimpleStatement(cqlText, parameters), ct) ? 1 : 0);
        }, ct);

    public static Task<TableDataMutationResult> DeleteAsync(DatabaseInstance database, string connectionString, string table, Dictionary<string, object?> key, CancellationToken ct) =>
        MutateAsync(database, connectionString, table, async (cql, columns) =>
        {
            if (!ValidKey(columns, key)) return KeyError();
            var keys = key.Keys.ToList();
            var cqlText = $"DELETE FROM {Table(database.DatabaseName, table)} WHERE {string.Join(" AND ", keys.Select(c => $"{CassandraCql.QuoteIdentifier(c)} = fromJson(?)"))} IF EXISTS";
            return new TableDataMutationResult(true, null,
                await AppliedAsync(cql, new SimpleStatement(cqlText, keys.Select(c => (object)Json(key[c])).ToArray()), ct) ? 1 : 0);
        }, ct);

    public static TableDataMutationResult DuplicateNotSupported() => Fail(
        "Duplicar não se aplica ao Cassandra: a chave primária define a identidade da linha. Insira uma nova linha com outra chave.",
        "Duplicate does not apply to Cassandra: the primary key defines row identity. Insert a new row with another key.");

    private static async Task<TableDataMutationResult> MutateAsync(DatabaseInstance database, string connectionString, string table,
        Func<CassandraCql.Connection, Dictionary<string, Column>, Task<TableDataMutationResult>> action, CancellationToken ct)
    {
        try
        {
            await using var cql = await CassandraCql.ConnectAsync(connectionString, database.DatabaseName, ct);
            var columns = (await ColumnsAsync(cql, database.DatabaseName, table, ct)).ToDictionary(c => c.Name, StringComparer.Ordinal);
            if (columns.Count == 0) return Fail("Tabela não encontrada no keyspace autorizado.", "Table not found in the authorized keyspace.");
            return await action(cql, columns);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is InvalidQueryException or SyntaxError or FormatException)
        {
            return Fail("Valor recusado pelo Cassandra. Confira o tipo de cada coluna.", "Value rejected by Cassandra. Check each column type.");
        }
        catch (Exception error)
        {
            return new TableDataMutationResult(false, Unavailable(error), 0);
        }
    }

    private static async Task<List<Column>> ColumnsAsync(CassandraCql.Connection cql, string keyspace, string table, CancellationToken ct) =>
        (await cql.ExecuteAsync(new SimpleStatement(
            "SELECT column_name, type, kind, position FROM system_schema.columns WHERE keyspace_name = ? AND table_name = ?", keyspace, table), ct))
        .Select(row => new Column(row.GetValue<string>("column_name"), row.GetValue<string>("type"), row.GetValue<string>("kind"), row.GetValue<int>("position")))
        .OrderBy(c => c.Kind switch { "partition_key" => 0, "clustering" => 1, "static" => 2, _ => 3 }).ThenBy(c => c.Position).ThenBy(c => c.Name, StringComparer.Ordinal)
        .ToList();

    private static IEnumerable<string> PrimaryKey(Dictionary<string, Column> columns) =>
        columns.Values.Where(c => c.Kind is "partition_key" or "clustering").Select(c => c.Name);

    private static bool ValidKey(Dictionary<string, Column> columns, Dictionary<string, object?> key)
    {
        var primary = PrimaryKey(columns).ToHashSet(StringComparer.Ordinal);
        return primary.Count > 0 && key.Count == primary.Count && key.Keys.All(primary.Contains) && key.Values.All(v => !IsNull(v));
    }

    // Conditional writes return a single row whose [applied] column tells whether the condition held.
    private static async Task<bool> AppliedAsync(CassandraCql.Connection cql, SimpleStatement statement, CancellationToken ct)
    {
        statement.SetSerialConsistencyLevel(ConsistencyLevel.LocalSerial);
        var row = (await cql.ExecuteAsync(statement, ct)).FirstOrDefault();
        return row is not null && row.GetValue<bool>("[applied]");
    }

    private static TableDataMutationResult KeyError() => Fail(
        "Informe exatamente a chave primária completa (partição e clustering) da linha.",
        "Provide exactly the full primary key (partition and clustering) of the row.");

    private static TableDataMutationResult Fail(string pt, string en) => new(false, LocalizedText.Select(pt, en), 0);

    private static string Table(string keyspace, string table) => $"{CassandraCql.QuoteIdentifier(keyspace)}.{CassandraCql.QuoteIdentifier(table)}";

    private static bool IsNull(object? value) => value is null || value is JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };

    private static string Json(object? value) => value switch
    {
        null => "null",
        JsonElement element => element.GetRawText(),
        _ => JsonSerializer.Serialize(value)
    };

    private static object? Display(object? value) => value switch
    {
        null => null,
        string or bool or int or long or short or sbyte or float or double or decimal => value,
        System.Numerics.BigInteger big => big.ToString(),
        DateTimeOffset date => date.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
        DateTime date => date.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
        Guid or TimeUuid or LocalDate or LocalTime or Duration or System.Net.IPAddress => value.ToString(),
        byte[] bytes => "0x" + Convert.ToHexString(bytes).ToLowerInvariant(),
        IDictionary dictionary => JsonSerializer.Serialize(dictionary.Keys.Cast<object>().ToDictionary(k => Convert.ToString(Display(k)) ?? "", k => Display(dictionary[k]))),
        IEnumerable sequence => JsonSerializer.Serialize(sequence.Cast<object?>().Select(Display)),
        _ => value.ToString()
    };
}
