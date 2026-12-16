using System;
using System.Collections.Generic;

namespace DunckOps.Application.Common.Security;

public static class DatabasePermissionCatalog
{
    private static readonly HashSet<string> Grantable = new(StringComparer.Ordinal)
    {
        PermissionNames.DatabaseView,
        PermissionNames.TestConnection,
        PermissionNames.BackupView,
        PermissionNames.BackupTrigger,
        PermissionNames.PitrView,
        PermissionNames.PitrRestore,
        PermissionNames.DataRead,
        PermissionNames.DataWrite,
        PermissionNames.StandbyManage,
        PermissionNames.StandbyPromote,
        PermissionNames.AuditView
    };

    public static bool IsGrantable(string permission) => Grantable.Contains(permission);

    public static string? Normalize(string? permission) => permission?.Trim().ToLowerInvariant() switch
    {
        "view" or PermissionNames.DatabaseView => PermissionNames.DatabaseView,
        "test_connection" => PermissionNames.TestConnection,
        "view_backups" or PermissionNames.BackupView => PermissionNames.BackupView,
        "backup" or "run_backup" or PermissionNames.BackupTrigger => PermissionNames.BackupTrigger,
        "view_pitr" or PermissionNames.PitrView => PermissionNames.PitrView,
        "restore" or "run_restore" or PermissionNames.PitrRestore => PermissionNames.PitrRestore,
        "view_audit_logs" or PermissionNames.AuditView => PermissionNames.AuditView,
        "query" or "run_query" or PermissionNames.DataRead => PermissionNames.DataRead,
        PermissionNames.DataWrite => PermissionNames.DataWrite,
        PermissionNames.StandbyManage => PermissionNames.StandbyManage,
        PermissionNames.StandbyPromote => PermissionNames.StandbyPromote,
        _ => null
    };
}
