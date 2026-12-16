namespace DunckOps.Application.Common.Security;

public static class PermissionNames
{
    public const string DatabaseView = "database:view";
    public const string BackupView = "backup:view";
    public const string BackupTrigger = "backup:trigger";
    public const string PitrView = "pitr:view";
    public const string PitrRestore = "pitr:restore";
    public const string DataRead = "data:read";
    public const string DataWrite = "data:write";
    public const string DataSchema = "data:schema";
    public const string StandbyManage = "standby:manage";
    public const string StandbyPromote = "standby:promote";
    public const string AuditView = "audit:view";

    public const string View = "view";
    public const string Manage = "manage";
    public const string TestConnection = "test_connection";
    public const string ViewBackups = "view_backups";
    public const string RunBackup = "run_backup";
    public const string ViewPitr = "view_pitr";
    public const string RunRestore = "run_restore";
    public const string ViewAuditLogs = "view_audit_logs";
    public const string RunQuery = "run_query";
}
