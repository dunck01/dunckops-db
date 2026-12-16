using System.Collections;
using System.Text.RegularExpressions;
using DunckOps.Application.Common.Exceptions;

namespace DunckOps.Application.Common.Helpers;

public static class ReadOnlyQueryGuard
{
    public static string MySql(string query, string authorizedDatabaseName, int maxRows)
    {
        if (string.IsNullOrWhiteSpace(authorizedDatabaseName) || maxRows is < 1 or > 1000) Reject();
        var trimmed = (query ?? string.Empty).Trim().TrimEnd(';').Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) Reject();

        // Fast-path for simple table-browser reads
        const string id = @"(?:`(?:[^`]|``)+`|""(?:[^""]|"")+""|[A-Za-z_][A-Za-z0-9_$]*)";
        var match = Regex.Match(trimmed, @"\ASELECT\s+(?<field>\*|COUNT\s*\(\s*\*\s*\)|1)" +
            @"(?:\s+FROM\s+(?:(?<db>" + id + @")\s*\.\s*)?(?<table>" + id + @"))?" +
            @"(?:\s+LIMIT\s+(?<limit>[0-9]+)(?:\s+OFFSET\s+(?<offset>[0-9]+))?)?\z", RegexOptions.IgnoreCase);
        if (match.Success)
        {
            static string Unquote(string value) => value.StartsWith('`') ? value[1..^1].Replace("``", "`") :
                value.StartsWith('"') ? value[1..^1].Replace("\"\"", "\"") : value;
            var schema = match.Groups["db"].Success ? Unquote(match.Groups["db"].Value) : authorizedDatabaseName;
            if (!schema.Equals(authorizedDatabaseName, StringComparison.OrdinalIgnoreCase) ||
                schema.Equals("mysql", StringComparison.OrdinalIgnoreCase) || schema.Equals("sys", StringComparison.OrdinalIgnoreCase) ||
                schema.Equals("information_schema", StringComparison.OrdinalIgnoreCase) || schema.Equals("performance_schema", StringComparison.OrdinalIgnoreCase)) Reject();
            var limit = maxRows;
            if (match.Groups["limit"].Success)
            {
                if (!int.TryParse(match.Groups["limit"].Value, out var requested) || requested < 1) Reject();
                limit = Math.Min(limit, requested);
            }
            var offset = 0;
            if (match.Groups["offset"].Success && !int.TryParse(match.Groups["offset"].Value, out offset)) Reject();
            var field = match.Groups["field"].Value == "1" ? "1" : match.Groups["field"].Value == "*" ? "*" : "COUNT(*)";
            var table = match.Groups["table"].Success ? Unquote(match.Groups["table"].Value) : "";
            if (field != "1" && table.Length == 0) Reject();
            static string Quote(string value) => "`" + value.Replace("`", "``") + "`";
            return "SELECT " + field + (table.Length == 0 ? "" : " FROM " + Quote(schema) + "." + Quote(table)) + $" LIMIT {limit} OFFSET {offset}";
        }

        // General read-only MySQL/MariaDB query guard (backed by START TRANSACTION READ ONLY at the connection level)
        var withoutStrings = Regex.Replace(trimmed, @"'(?:[^'\\]|\\.|'')*'|""(?:[^""\\]|\\.|"""")*""|`(?:[^`]|``)*`", "''");
        if (withoutStrings.Contains(';')) Reject();

        if (!Regex.IsMatch(withoutStrings, @"\A\s*(SELECT|WITH|EXPLAIN|SHOW|DESCRIBE|DESC)\b", RegexOptions.IgnoreCase))
            Reject();

        if (Regex.IsMatch(withoutStrings, @"\b(INSERT|UPDATE|DELETE|DROP|ALTER|TRUNCATE|CREATE|REPLACE|GRANT|REVOKE|CALL|EXECUTE|PREPARE|DEALLOCATE|HANDLER|LOAD\s+DATA|LOAD_FILE|INTO\s+OUTFILE|INTO\s+DUMPFILE|INTO\s+@|FOR\s+UPDATE|LOCK\s+IN\s+SHARE\s+MODE|SLEEP\s*\(|BENCHMARK\s*\(|GET_LOCK\s*\(|RELEASE_LOCK\s*\()\b", RegexOptions.IgnoreCase))
            Reject();

        if (Regex.IsMatch(withoutStrings, @"\b(mysql|performance_schema|sys)\s*\.", RegexOptions.IgnoreCase))
            Reject();

        if (Regex.IsMatch(withoutStrings, @"\A\s*(SELECT|WITH)\b", RegexOptions.IgnoreCase) &&
            !Regex.IsMatch(withoutStrings, @"\bLIMIT\s+\d+", RegexOptions.IgnoreCase))
        {
            return $"{trimmed} LIMIT {maxRows}";
        }

        return trimmed;
    }

    private static void Reject() => throw new ForbiddenException(LocalizedText.Select("Consulta fora do subconjunto de leitura permitido para este banco.", "Query outside the read-only subset allowed for this database."));
}
