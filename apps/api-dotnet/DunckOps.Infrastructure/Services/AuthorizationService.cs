using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Security;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Infrastructure.Services;

public class AuthorizationService : IAuthorizationService
{
    private readonly IApplicationDbContext _context;

    public AuthorizationService(IApplicationDbContext context, IApiKeyScope? apiKeyScope = null)
    {
        _context = context;
        _roleCap = apiKeyScope?.RoleCap;
    }

    private readonly CompanyRole? _roleCap;
    // API tokens never exceed the role chosen when they were created (higher enum value = less privilege).
    private CompanyRole Effective(CompanyRole role) => _roleCap is { } cap && cap > role ? cap : role;

    private CompanyRole RoleForPermission(CompanyRole role, string permission) =>
        permission is PermissionNames.DatabaseView or PermissionNames.BackupView or PermissionNames.PitrView or PermissionNames.AuditView
            ? role : Effective(role);

    public async Task<bool> HasRoleAtLeastAsync(Guid companyId, Guid userId, string requiredRole, CancellationToken cancellationToken)
    {
        var member = await _context.CompanyMembers
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.CompanyId == companyId && m.UserId == userId && m.IsActive && m.User.IsActive, cancellationToken);

        if (member == null) return false;
        
        return requiredRole.Trim().ToLowerInvariant() switch
        {
            "owner" => Effective(member.Role) == CompanyRole.Owner,
            "admin" => Effective(member.Role) is CompanyRole.Owner or CompanyRole.Admin,
            "user" => true,
            _ => false
        };
    }

    public async Task<List<Guid>?> GetAccessibleDatabaseIdsForPermissionAsync(Guid companyId, Guid userId, string permission, CancellationToken cancellationToken)
    {
        var normalizedPermission = NormalizePermission(permission);
        if (normalizedPermission == null) return new List<Guid>();

        var member = await _context.CompanyMembers
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.CompanyId == companyId && m.UserId == userId && m.IsActive && m.User.IsActive, cancellationToken);

        if (member == null) return new List<Guid>();

        if (RoleForPermission(member.Role, normalizedPermission) is CompanyRole.Owner or CompanyRole.Admin)
        {
            return null; // Means ALL
        }
        if (Effective(member.Role) != CompanyRole.User) return new List<Guid>();

        var grants = await _context.DatabaseAccesss
            .AsNoTracking()
            .Where(da => da.CompanyId == companyId && da.UserId == userId && da.IsActive)
            .ToListAsync(cancellationToken);

        return grants
            .Where(da => GrantContainsPermission(da.Permissions, normalizedPermission))
            .Select(da => da.DatabaseInstanceId)
            .ToList();
    }

    public async Task<List<Guid>?> GetAccessibleProjectIdsForPermissionAsync(Guid companyId, Guid userId, string permission, CancellationToken cancellationToken)
    {
        var accessibleDatabaseIds = await GetAccessibleDatabaseIdsForPermissionAsync(companyId, userId, permission, cancellationToken);
        if (accessibleDatabaseIds == null)
        {
            return null;
        }

        if (accessibleDatabaseIds.Count == 0)
        {
            return new List<Guid>();
        }

        return await _context.DatabaseInstances
            .AsNoTracking()
            .Where(d => d.CompanyId == companyId && accessibleDatabaseIds.Contains(d.Id))
            .Select(d => d.ProjectId)
            .Distinct()
            .ToListAsync(cancellationToken);
    }

    public async Task<DatabaseInstance?> AssertDatabasePermissionAsync(Guid companyId, Guid userId, Guid databaseId, string permission, CancellationToken cancellationToken)
    {
        var normalizedPermission = NormalizePermission(permission);
        if (normalizedPermission == null) return null;

        var database = await _context.DatabaseInstances
            .Include(d => d.StorageConfig)
            .Include(d => d.ConnectionSecret)
            .Include(d => d.Project)
            .FirstOrDefaultAsync(d => d.Id == databaseId && d.CompanyId == companyId, cancellationToken);

        if (database == null) return null;

        var member = await _context.CompanyMembers
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.CompanyId == companyId && m.UserId == userId && m.IsActive && m.User.IsActive, cancellationToken);

        if (member == null)
        {
            return null;
        }

        if (RoleForPermission(member.Role, normalizedPermission) is CompanyRole.Owner or CompanyRole.Admin)
        {
            return database;
        }
        if (Effective(member.Role) != CompanyRole.User) return null;

        var grant = await _context.DatabaseAccesss
            .AsNoTracking()
            .FirstOrDefaultAsync(da => da.CompanyId == companyId && da.UserId == userId && da.DatabaseInstanceId == databaseId && da.IsActive, cancellationToken);

        if (grant == null || !GrantContainsPermission(grant.Permissions, normalizedPermission))
        {
            return null;
        }

        return database;
    }

    private static string? NormalizePermission(string? permission)
    {
        return permission?.Trim().ToLowerInvariant() switch
        {
            "alerts.acknowledge" => "alerts.acknowledge",
            "view" or PermissionNames.DatabaseView => PermissionNames.DatabaseView,
            "manage" => PermissionNames.Manage,
            "test_connection" => PermissionNames.TestConnection,
            "view_backups" or PermissionNames.BackupView => PermissionNames.BackupView,
            "backup" or "run_backup" or PermissionNames.BackupTrigger => PermissionNames.BackupTrigger,
            "view_pitr" or PermissionNames.PitrView => PermissionNames.PitrView,
            "restore" or "run_restore" or PermissionNames.PitrRestore => PermissionNames.PitrRestore,
            "view_audit_logs" or "viewauditlogs" or PermissionNames.AuditView => PermissionNames.AuditView,
            "query" or "run_query" or PermissionNames.DataRead => PermissionNames.DataRead,
            PermissionNames.DataWrite => PermissionNames.DataWrite,
            PermissionNames.DataSchema => PermissionNames.DataSchema,
            PermissionNames.StandbyManage => PermissionNames.StandbyManage,
            PermissionNames.StandbyPromote => PermissionNames.StandbyPromote,
            _ => null
        };
    }

    private static bool PermissionListContains(string? permissionsJson, string permission)
    {
        if (string.IsNullOrWhiteSpace(permissionsJson))
        {
            return false;
        }

        // Accept exact legacy scalar grants without treating "manage" as a wildcard.
        if (!permissionsJson.TrimStart().StartsWith("[", StringComparison.Ordinal))
        {
            return NormalizePermission(permissionsJson) == permission;
        }

        try
        {
            var permissions = JsonSerializer.Deserialize<string[]>(permissionsJson);
            if (permissions == null || permissions.Any(string.IsNullOrWhiteSpace))
            {
                return false;
            }

            var normalizedPermissions = permissions.Select(NormalizePermission).ToArray();
            return normalizedPermissions.All(p => p != null) && normalizedPermissions.Contains(permission);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool GrantContainsPermission(string? permissionsJson, string permission) =>
        PermissionListContains(permissionsJson, permission == "alerts.acknowledge" ? PermissionNames.DatabaseView : permission) ||
        (permission == PermissionNames.PitrView && PermissionListContains(permissionsJson, PermissionNames.PitrRestore));
}
