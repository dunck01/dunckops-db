using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Common.Security;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Application.Commands.Companies;

public record UpdateMemberCommand(Guid CompanyId, Guid InviterUserId, Guid TargetUserId, string? Name, string? Email, string Role, string AccessScope, List<Guid>? DatabaseIds, string[]? Permissions = null, string? RequestIpAddress = null, string? RequestUserAgent = null) : IRequest<bool>, IAuditableCommand
{
    public string ActionName => "member.update";
    public string EntityType => "CompanyMember";
    public Guid? EntityId => TargetUserId;
    public string? IpAddress => RequestIpAddress;
    public string? UserAgent => RequestUserAgent;
    public object AuditMetadata => new
    {
        TargetUserId,
        Role,
        AccessScope,
        DatabaseIds,
        Permissions,
        NameChanged = !string.IsNullOrWhiteSpace(Name),
        EmailChanged = !string.IsNullOrWhiteSpace(Email)
    };
}

public class UpdateMemberCommandHandler : IRequestHandler<UpdateMemberCommand, bool>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;

    public UpdateMemberCommandHandler(IApplicationDbContext context, IAuthorizationService authorizationService)
    {
        _context = context;
        _authorizationService = authorizationService;
    }

    public async Task<bool> Handle(UpdateMemberCommand request, CancellationToken cancellationToken)
    {
        var inviter = await _context.CompanyMembers.AsNoTracking()
            .FirstOrDefaultAsync(m => m.CompanyId == request.CompanyId && m.UserId == request.InviterUserId, cancellationToken);

        if (inviter == null || inviter.Role is not (CompanyRole.Owner or CompanyRole.Admin))
            throw new UnauthorizedAccessException("Apenas Owner e Admin podem editar membros.");

        var role = ParseRole(request.Role);
        var accessScope = ParseAccessScope(request.AccessScope);

        if (request.InviterUserId == request.TargetUserId)
            throw new ConflictException(LocalizedText.Select("Não é permitido alterar os próprios privilégios por este fluxo.", "You cannot change your own privileges through this flow."));

        var targetMember = await _context.CompanyMembers
            .FirstOrDefaultAsync(m => m.CompanyId == request.CompanyId && m.UserId == request.TargetUserId, cancellationToken);

        if (targetMember == null)
            throw new KeyNotFoundException(LocalizedText.Select("Membro não encontrado na companhia.", "Member not found in the company."));

        if (inviter.Role == CompanyRole.Admin &&
            accessScope == AccessScope.AllDatabases &&
            targetMember.AccessScope != AccessScope.AllDatabases)
        {
            throw new UnauthorizedAccessException(LocalizedText.Select("Somente Owner pode conceder escopo para todos os bancos.", "Only an Owner can grant access to all databases."));
        }
        if (inviter.Role == CompanyRole.Admin && targetMember.Role is (CompanyRole.Admin or CompanyRole.Owner))
            throw new UnauthorizedAccessException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Administradores não podem editar outro administrador ou Owner.", "Administrators cannot edit another administrator or Owner."));

        if (inviter.Role == CompanyRole.Admin && role is (CompanyRole.Admin or CompanyRole.Owner) && role != targetMember.Role)
            throw new UnauthorizedAccessException("Somente Owner pode promover membro a administrador.");

        if (role == CompanyRole.User && accessScope != AccessScope.SelectedDatabases)
            throw new ArgumentException(LocalizedText.Select("Usuários padrão devem receber acesso por banco selecionado.", "Standard users must be granted access per selected database."), nameof(request.AccessScope));
        if (role is CompanyRole.Admin or CompanyRole.Owner && accessScope != AccessScope.AllDatabases)
            throw new ArgumentException("Owner e Admin possuem acesso global.", nameof(request.AccessScope));

        if (targetMember.Role == CompanyRole.Owner && role != CompanyRole.Owner)
        {
            var ownersCount = await _context.CompanyMembers.CountAsync(m => m.CompanyId == request.CompanyId && m.Role == CompanyRole.Owner, cancellationToken);
            if (ownersCount <= 1)
                throw new ConflictException(LocalizedText.Select("Não é possível rebaixar o único Dono da companhia. Adicione outro Dono primeiro.", "You cannot demote the only Owner of the company. Add another Owner first."));
        }

        await ValidateDatabaseIdsAsync(request.CompanyId, accessScope, request.DatabaseIds, cancellationToken);
        var permissions = ResolvePermissions(request.Permissions);
        if (inviter.Role != CompanyRole.Owner)
        {
            foreach (var databaseId in request.DatabaseIds ?? new List<Guid>())
            {
                foreach (var permission in permissions)
                {
                    var canDelegate = await _authorizationService.AssertDatabasePermissionAsync(
                        request.CompanyId, request.InviterUserId, databaseId, permission, cancellationToken);
                    if (canDelegate == null)
                        throw new UnauthorizedAccessException(LocalizedText.Select("Não é permitido conceder ação que o ator não possui neste banco.", "You cannot grant an action you do not have on this database."));
                }
            }
        }
        var previousRole = targetMember.Role;
        var previousAccessScope = targetMember.AccessScope;
        var replaceDatabaseAccess = request.DatabaseIds != null || request.Permissions != null ||
            (targetMember.Role == CompanyRole.User && role != CompanyRole.User);

        var user = await _context.Users.FirstOrDefaultAsync(u => u.Id == request.TargetUserId, cancellationToken);
        if (user != null)
        {
            if (!string.IsNullOrWhiteSpace(request.Name))
                user.UpdateName(request.Name);
            if (!string.IsNullOrWhiteSpace(request.Email))
                user.UpdateEmail(request.Email);
        }

        targetMember.Role = role;
        targetMember.AccessScope = accessScope;

        if (replaceDatabaseAccess)
        {
            var existingAccess = await _context.DatabaseAccesss
                .Where(d => d.CompanyId == request.CompanyId && d.UserId == request.TargetUserId)
                .ToListAsync(cancellationToken);

            _context.DatabaseAccesss.RemoveRange(existingAccess);

            if (targetMember.AccessScope == AccessScope.SelectedDatabases)
            {
                foreach (var dbId in request.DatabaseIds ?? new List<Guid>())
                {
                    _context.DatabaseAccesss.Add(new DatabaseAccess
                    {
                        CompanyId = request.CompanyId,
                        UserId = request.TargetUserId,
                        DatabaseInstanceId = dbId,
                        Permissions = JsonSerializer.Serialize(permissions)
                    });
                }
            }
        }

        if (request.DatabaseIds != null || request.Permissions != null ||
            role != previousRole || accessScope != previousAccessScope ||
            !string.IsNullOrWhiteSpace(request.Name) || !string.IsNullOrWhiteSpace(request.Email))
        {
            _context.AuditLogs.Add(new AuditLog
            {
                CompanyId = request.CompanyId,
                UserId = request.InviterUserId,
                EntityType = "CompanyMember",
                EntityId = targetMember.Id,
                Action = "member.update",
                IpAddress = request.RequestIpAddress,
                UserAgent = request.RequestUserAgent,
                Metadata = JsonSerializer.Serialize(new
                {
                    TargetUserId = request.TargetUserId,
                    Role = targetMember.Role.ToString(),
                    AccessScope = targetMember.AccessScope.ToString(),
                    DatabaseIds = request.DatabaseIds,
                    Permissions = request.Permissions,
                    NameChanged = !string.IsNullOrWhiteSpace(request.Name),
                    EmailChanged = !string.IsNullOrWhiteSpace(request.Email)
                })
            });
        }

        await _context.SaveChangesAsync(cancellationToken);
        return true;
    }

    private async Task ValidateDatabaseIdsAsync(Guid companyId, AccessScope accessScope, List<Guid>? databaseIds, CancellationToken cancellationToken)
    {
        var ids = databaseIds ?? new List<Guid>();
        if (ids.Distinct().Count() != ids.Count)
            throw new ArgumentException(LocalizedText.Select("DatabaseIds não pode conter bancos duplicados.", "DatabaseIds cannot contain duplicate databases."), nameof(databaseIds));

        if (accessScope != AccessScope.SelectedDatabases && ids.Count > 0)
            throw new ArgumentException(LocalizedText.Select("DatabaseIds só pode ser informado com SelectedDatabases.", "DatabaseIds can only be provided with SelectedDatabases."), nameof(databaseIds));

        if (ids.Count == 0)
            return;

        var validCount = await _context.DatabaseInstances.AsNoTracking()
            .CountAsync(d => d.CompanyId == companyId && ids.Contains(d.Id), cancellationToken);
        if (validCount != ids.Count)
            throw new ArgumentException(LocalizedText.Select("Todos os bancos informados devem pertencer à empresa.", "All provided databases must belong to the company."), nameof(databaseIds));
    }

    private static CompanyRole ParseRole(string? value)
    {
        var candidate = value?.Trim();
        if (string.IsNullOrEmpty(candidate) ||
            !Enum.GetNames<CompanyRole>().Any(name => string.Equals(name, candidate, StringComparison.OrdinalIgnoreCase)) ||
            !Enum.TryParse(candidate, true, out CompanyRole role))
            throw new ArgumentException(LocalizedText.Select("Role inválido.", "Invalid role."), nameof(value));

        return role;
    }

    private static AccessScope ParseAccessScope(string? value)
    {
        var candidate = value?.Trim();
        if (string.IsNullOrEmpty(candidate) ||
            !Enum.GetNames<AccessScope>().Any(name => string.Equals(name, candidate, StringComparison.OrdinalIgnoreCase)) ||
            !Enum.TryParse(candidate, true, out AccessScope accessScope))
            throw new ArgumentException(LocalizedText.Select("AccessScope inválido.", "Invalid AccessScope."), nameof(value));

        return accessScope;
    }

    private static string[] ResolvePermissions(string[]? requestedPermissions)
    {
        var permissions = requestedPermissions ?? Array.Empty<string>();

        var normalized = permissions.Select(NormalizePermission).ToArray();
        if (normalized.Any(permission => permission == null || !DatabasePermissionCatalog.IsGrantable(permission)) ||
            normalized.Distinct().Count() != normalized.Length)
            throw new ArgumentException(LocalizedText.Select("A lista de permissões contém valores inválidos ou duplicados.", "The permission list contains invalid or duplicate values."), nameof(requestedPermissions));

        var grants = normalized.Select(permission => permission!).ToList();
        if (grants.Count > 0 && !grants.Contains(PermissionNames.DatabaseView, StringComparer.Ordinal))
            grants.Insert(0, PermissionNames.DatabaseView);
        return grants.ToArray();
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
