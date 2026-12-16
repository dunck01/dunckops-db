using System.Text.RegularExpressions;

namespace DunckOps.Infrastructure.Adapters;

// Accepts one CQL SELECT on a table of the authorized keyspace. OFFSET is not CQL: it is
// emulated by the caller with paging, bounded by MaxOffset. Writes go through the table editor.
internal static class CassandraReadOnlyQueryGuard
{
    public const int MaxOffset = 10_000;

    // Capped: the product row limit (not the user's LIMIT) bounded the window.
    public sealed record GuardedQuery(string Cql, int Limit, int Offset, bool Capped);

    private static readonly Regex Select = new(
        @"\A\s*SELECT\s+(?<projection>.+?)\s+FROM\s+(?:(?<ks>""(?:[^""]|"""")+""|[a-zA-Z][a-zA-Z0-9_]*)\s*\.\s*)?(?<table>""(?:[^""]|"""")+""|[a-zA-Z][a-zA-Z0-9_]*)(?<rest>(?:\s+.*?)?)\s*;?\s*\z",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);

    private static readonly Regex Paging = new(@"\s+LIMIT\s+(?<limit>\d{1,9})(?:\s+OFFSET\s+(?<offset>\d{1,9}))?\s*\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static GuardedQuery Guard(string query, string keyspace, int maxRows)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > 8192) Reject();
        var withoutStrings = Regex.Replace(query, @"'(?:[^']|'')*'", "''");
        if (withoutStrings.TrimEnd().TrimEnd(';').Contains(';') || withoutStrings.Contains("--") || withoutStrings.Contains("/*") || withoutStrings.Contains("//"))
            Reject();
        var match = Select.Match(query);
        if (!match.Success) Reject();
        if (match.Groups["ks"].Success && Unquote(match.Groups["ks"].Value) != keyspace) Reject();
        var table = Unquote(match.Groups["table"].Value);
        if (table.Length == 0) Reject();

        var rest = match.Groups["rest"].Value;
        var restWithoutStrings = Regex.Replace(rest, @"'(?:[^']|'')*'", "''");
        // Full-cluster scans on non-key predicates can overload a node; require key-based access.
        if (Regex.IsMatch(restWithoutStrings, @"\bALLOW\s+FILTERING\b", RegexOptions.IgnoreCase)) Reject();
        if (Regex.IsMatch(match.Groups["projection"].Value, @";", RegexOptions.IgnoreCase)) Reject();

        var limit = int.MaxValue;
        var offset = 0;
        var paging = Paging.Match(rest);
        if (paging.Success)
        {
            if (!int.TryParse(paging.Groups["limit"].Value, out limit) || limit < 1) Reject();
            if (paging.Groups["offset"].Success && (!int.TryParse(paging.Groups["offset"].Value, out offset) || offset > MaxOffset)) Reject();
            rest = rest[..paging.Index];
        }
        var capped = limit > maxRows;
        limit = Math.Min(limit, maxRows);
        if (Regex.IsMatch(Regex.Replace(rest, @"'(?:[^']|'')*'", "''"), @"\b(LIMIT|OFFSET)\b", RegexOptions.IgnoreCase)) Reject();

        // One extra row under the product cap lets the caller report truncation instead of a partial result as complete.
        var cql = $"SELECT {match.Groups["projection"].Value.Trim()} FROM {CassandraCql.QuoteIdentifier(keyspace)}.{CassandraCql.QuoteIdentifier(table)}{rest.TrimEnd()} LIMIT {limit + offset + (capped ? 1 : 0)}";
        return new GuardedQuery(cql, limit, offset, capped);
    }

    private static string Unquote(string identifier) =>
        identifier.StartsWith('"') ? identifier[1..^1].Replace("\"\"", "\"") : identifier.ToLowerInvariant();

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    public static void Reject() => throw new ArgumentException(
        DunckOps.Application.Common.Helpers.LocalizedText.Select("Consulta CQL não permitida. Use um único SELECT sobre uma tabela do keyspace autorizado, sem ALLOW FILTERING.", "CQL query not allowed. Use a single SELECT on a table of the authorized keyspace, without ALLOW FILTERING."));
}
