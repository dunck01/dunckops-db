namespace DunckOps.Domain.Enums;

public enum DatabasePermission
{
    View,
    Manage,
    TestConnection,
    ViewBackups,
    RunBackup,
    ViewPitr,
    RunRestore,
    ViewAuditLogs,
    RunQuery,
}
