using System.Text.RegularExpressions;

namespace DunckOps.Application.Common.Helpers;

// Fixed, language-independent codes for restore into a NEW database (MySQL, MariaDB, MongoDB).
// Agent/runtime codes are mapped here; anything else becomes the generic restore.load_failed.
public static class EngineRestoreErrors
{
    private static readonly Dictionary<string, string> AgentCodes = new(StringComparer.Ordinal)
    {
        ["restore_target_mismatch"] = "restore_target_mismatch",
        ["destination_not_empty"] = "restore.destination_not_empty",
        ["target_not_covered_by_sealed_transactions"] = "restore.target_not_covered",
        ["target_outside_coverage"] = "restore.target_not_covered",
        ["target_before_snapshot"] = "restore.target_not_covered",
        ["source_database_missing"] = "restore.source_database_missing",
        ["export_failed"] = "restore.export_failed",
        ["import_failed"] = "restore.import_failed"
    };

    public static readonly IReadOnlySet<string> Codes = AgentCodes.Values.ToHashSet(StringComparer.Ordinal);

    public static string? Map(string? agentCode)
    {
        if (string.IsNullOrEmpty(agentCode)) return null;
        // MySQL runtime failures arrive as runtime_<mode>_<code>.
        var match = Regex.Match(agentCode, "^runtime_(?:export|import|validate|copy|inspect)_([a-z0-9_]+)$");
        var code = match.Success ? match.Groups[1].Value : agentCode;
        return AgentCodes.TryGetValue(code, out var mapped) ? mapped : null;
    }
}
