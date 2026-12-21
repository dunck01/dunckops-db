using System.Text.RegularExpressions;

namespace DunckOps.Application.Common.Helpers;

/// <summary>
/// Separates the application's own statements from internal ones in pg_stat_statements:
/// catalog/introspection queries (DunckOps metrics, drivers, ORMs), backup and WAL
/// control (WAL-G, DunckOps), and session/transaction/utility commands. The query
/// performance view shows only what the database's applications actually run.
/// </summary>
public static class InternalQueryFilter
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(100);

    private static readonly Regex LeadingComments = new(
        @"\A(\s|--[^\n]*\n?|/\*.*?\*/)*",
        RegexOptions.Singleline | RegexOptions.CultureInvariant,
        Timeout);

    // System schemas, statistics views and server functions.
    private static readonly Regex SystemReference = new(
        @"\b(pg_catalog|information_schema|pg_toast)\b"
        + @"|\bpg_(stat|statio)_\w+"
        + @"|\bpg_(backup_start|backup_stop|start_backup|stop_backup|switch_wal|switch_xlog|create_restore_point"
        + @"|walfile_name\w*|xlogfile_name\w*|current_wal_\w+|current_xlog_\w+|last_wal_\w+|last_xact_replay_timestamp"
        + @"|is_in_recovery|wal_lsn_diff|control_\w+|postmaster_start_time|conf_load_time|reload_conf"
        + @"|database_size|size_pretty|total_relation_size|relation_size|table_size|indexes_size"
        + @"|terminate_backend|cancel_backend|blocking_pids|ls_\w+|read_file\w*|settings|extension|available_extensions"
        + @"|database|namespace|type|class|attribute|attrdef|index|indexes|roles|authid|auth_members|tablespace"
        + @"|replication_slots|locks|proc|constraint|description|depend|trigger|inherits|enum|range|collation"
        + @"|sequence|sequences|tables|views|matviews|policy|policies|user|shadow|am|opclass|operator|language"
        + @"|event_trigger|publication|subscription|get_\w+|has_\w+|encoding_to_char|advisory_\w+|try_advisory_\w+)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        Timeout);

    // Session, transaction and server-level commands (not application workload).
    private static readonly Regex UtilityStatement = new(
        @"\A(SET|SHOW|RESET|DISCARD|CHECKPOINT|BEGIN|COMMIT|END|ROLLBACK|ABORT|SAVEPOINT|RELEASE|PREPARE\s+TRANSACTION"
        + @"|START\s+TRANSACTION|LISTEN|UNLISTEN|NOTIFY|DEALLOCATE|VACUUM|ANALYZE|REINDEX|LOAD"
        + @"|(CREATE|DROP|ALTER)\s+(DATABASE|ROLE|USER|GROUP|EXTENSION|SYSTEM|TABLESPACE|PUBLICATION|SUBSCRIPTION))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        Timeout);

    // Connection health checks: SELECT 1, SELECT $1, SELECT version(), SELECT current_*.
    private static readonly Regex HealthCheck = new(
        @"\ASELECT\s+(\$\d+|\d+|version\(\)|current_\w+(\(\))?)\s*;?\s*\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        Timeout);

    public static bool IsInternal(string? queryText)
    {
        if (string.IsNullOrWhiteSpace(queryText))
        {
            return true;
        }

        try
        {
            var statement = LeadingComments.Replace(queryText, string.Empty, 1);
            if (statement.Length == 0 || statement.StartsWith("<insufficient privilege>", StringComparison.Ordinal))
            {
                return true;
            }

            return UtilityStatement.IsMatch(statement)
                || HealthCheck.IsMatch(statement)
                || SystemReference.IsMatch(statement);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }
}
