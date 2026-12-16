using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Common.Security;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Application.Commands.Identity;

public record UpdateUserDatabaseAccessCommand(
    Guid CompanyId,
    Guid ActorUserId,
    Guid UserId,
    List<DatabaseAccessInput> DatabaseAccess,
    string? RequestIpAddress = null,
    string? RequestUserAgent = null
) : IRequest<bool>, IAuditableCommand
{
    public string ActionName => "member.database_access.update";
    public string EntityType => "User";
    public Guid? EntityId => UserId;
    public string? IpAddress => RequestIpAddress;
    public string? UserAgent => RequestUserAgent;
    public object AuditMetadata => new
    {
        TargetUserId = UserId,
        Grants = DatabaseAccess?.Select(grant => new { grant.DatabaseInstanceId, grant.Permissions }).ToArray()
    };
}

public record DatabaseAccessInput(Guid DatabaseInstanceId, string[] Permissions);

public class UpdateUserDatabaseAccessCommandHandler : IRequestHandler<UpdateUserDatabaseAccessCommand, bool>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;

    public UpdateUserDatabaseAccessCommandHandler(
        IApplicationDbContext context,
        IAuthorizationService authorizationService)
    {
        _context = context;
        _authorizationService = authorizationService;
    }

    public async Task<bool> Handle(UpdateUserDatabaseAccessCommand request, CancellationToken cancellationToken)
    {
        var actor = await _context.CompanyMembers
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.CompanyId == request.CompanyId && m.UserId == request.ActorUserId, cancellationToken);

        if (actor == null || actor.Role is not (CompanyRole.Owner or CompanyRole.Admin))
        {
            throw new ForbiddenException("Apenas Owner ou Admin da empresa pode alterar grants.");
        }

        var member = await _context.CompanyMembers
            .FirstOrDefaultAsync(m => m.CompanyId == request.CompanyId && m.UserId == request.UserId, cancellationToken);

        if (member == null)
        {
            throw new NotFoundException("User not found in company");
        }

        if (member.Role != CompanyRole.User)
        {
            throw new ForbiddenException(LocalizedText.Select("Grants por banco só se aplicam a usuários padrão.", "Per-database grants apply only to standard users."));
        }

        if (request.DatabaseAccess == null || request.DatabaseAccess.Any(access => access == null))
        {
            throw new BusinessException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Lista de database-access inválida.", "Invalid database-access list."));
        }

        var dbIds = request.DatabaseAccess.Select(d => d.DatabaseInstanceId).ToList();
        if (dbIds.Distinct().Count() != dbIds.Count)
        {
            throw new BusinessException(LocalizedText.Select("Database-access contem bancos duplicados.", "Database-access contains duplicate databases."));
        }

        var normalizedAccess = request.DatabaseAccess.Select(access =>
        {
            if (access.Permissions == null)
            {
                throw new BusinessException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Lista de permissões inválida.", "Invalid permission list."));
            }

            var normalizedPermissions = new List<string>(access.Permissions.Length);
            var uniquePermissions = new HashSet<string>(StringComparer.Ordinal);
            foreach (var permission in access.Permissions)
            {
                var normalized = NormalizePermission(permission);
                if (normalized == null || !DatabasePermissionCatalog.IsGrantable(normalized))
                {
                    throw new BusinessException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Grant contém permissão desconhecida ou inválida.", "Grant contains an unknown or invalid permission."));
                }

                if (!uniquePermissions.Add(normalized))
                {
                    throw new BusinessException(LocalizedText.Select("Grant contem permissoes duplicadas.", "The grant contains duplicate permissions."));
                }

                normalizedPermissions.Add(normalized);
            }

            if (normalizedPermissions.Count > 0 && !normalizedPermissions.Contains(PermissionNames.DatabaseView, StringComparer.Ordinal))
                normalizedPermissions.Insert(0, PermissionNames.DatabaseView);

            return (access.DatabaseInstanceId, Permissions: normalizedPermissions.ToArray());
        }).ToList();

        var validCount = await _context.DatabaseInstances
            .CountAsync(d => d.CompanyId == request.CompanyId && dbIds.Contains(d.Id), cancellationToken);

        if (validCount != dbIds.Count)
        {
            throw new BusinessException("One or more databases do not belong to this company");
        }

        _context.AuditLogs.Add(new AuditLog
        {
            CompanyId = request.CompanyId,
            UserId = request.ActorUserId,
            EntityType = "User",
            EntityId = request.UserId,
            Action = "member.database_access.update.attempt",
            IpAddress = request.RequestIpAddress,
            UserAgent = request.RequestUserAgent,
            Metadata = System.Text.Json.JsonSerializer.Serialize(new
            {
                TargetUserId = request.UserId,
                Grants = normalizedAccess.Select(access => new
                {
                    access.DatabaseInstanceId,
                    access.Permissions
                })
            })
        });
        await _context.SaveChangesAsync(cancellationToken);

        var existingAccess = await _context.DatabaseAccesss
            .Where(da => da.CompanyId == request.CompanyId && da.UserId == request.UserId)
            .ToListAsync(cancellationToken);
            
        _context.DatabaseAccesss.RemoveRange(existingAccess);

        var newAccess = normalizedAccess.Select(a => new DatabaseAccess
        {
            CompanyId = request.CompanyId,
            UserId = request.UserId,
            DatabaseInstanceId = a.DatabaseInstanceId,
            Permissions = System.Text.Json.JsonSerializer.Serialize(a.Permissions)
        }).ToList();

        _context.DatabaseAccesss.AddRange(newAccess);
        await _context.SaveChangesAsync(cancellationToken);

        return true;
    }

    private static string? NormalizePermission(string? permission) => permission?.Trim().ToLowerInvariant() switch
    {
        "view" or PermissionNames.DatabaseView => PermissionNames.DatabaseView,
        "manage" => PermissionNames.Manage,
        "test_connection" => PermissionNames.TestConnection,
        "view_backups" or PermissionNames.BackupView => PermissionNames.BackupView,
        "backup" or "run_backup" or PermissionNames.BackupTrigger => PermissionNames.BackupTrigger,
        "view_pitr" or PermissionNames.PitrView => PermissionNames.PitrView,
        "restore" or "run_restore" or PermissionNames.PitrRestore => PermissionNames.PitrRestore,
        "view_audit_logs" or PermissionNames.AuditView => PermissionNames.AuditView,
        "query" or "run_query" or PermissionNames.DataRead => PermissionNames.DataRead,
        PermissionNames.DataWrite => PermissionNames.DataWrite,
        PermissionNames.DataSchema => PermissionNames.DataSchema,
        PermissionNames.StandbyManage => PermissionNames.StandbyManage,
        PermissionNames.StandbyPromote => PermissionNames.StandbyPromote,
        _ => null
    };
}
