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

public record AddMemberCommand(Guid CompanyId, Guid InviterUserId, string Name, string Email, string Password, string Role, string AccessScope, List<Guid>? DatabaseIds, string[]? Permissions = null, string? RequestIpAddress = null, string? RequestUserAgent = null) : IRequest<AddMemberResult>, IAuditableCommand
{
    public string ActionName => "member.create";
    public string EntityType => "CompanyMember";
    public Guid? EntityId => null;
    public string? IpAddress => RequestIpAddress;
    public string? UserAgent => RequestUserAgent;
    public object AuditMetadata => new
    {
        Email,
        Role,
        AccessScope,
        DatabaseIds,
        Permissions
    };
}

public record AddMemberResult(Guid MemberId);

public class AddMemberCommandHandler : IRequestHandler<AddMemberCommand, AddMemberResult>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IPasswordHasher _passwordHasher;

    public AddMemberCommandHandler(
        IApplicationDbContext context,
        IAuthorizationService authorizationService,
        IPasswordHasher passwordHasher)
    {
        _context = context;
        _authorizationService = authorizationService;
        _passwordHasher = passwordHasher;
    }

    public async Task<AddMemberResult> Handle(AddMemberCommand request, CancellationToken cancellationToken)
    {
        var inviter = await _context.CompanyMembers.AsNoTracking()
            .FirstOrDefaultAsync(m => m.CompanyId == request.CompanyId && m.UserId == request.InviterUserId, cancellationToken);

        if (inviter == null || inviter.Role is not (CompanyRole.Owner or CompanyRole.Admin))
            throw new UnauthorizedAccessException("Apenas Owner e Admin podem adicionar membros.");

        var role = ParseRole(request.Role);
        var accessScope = ParseAccessScope(request.AccessScope);

        if (inviter.Role == CompanyRole.Admin && role is (CompanyRole.Admin or CompanyRole.Owner))
            throw new UnauthorizedAccessException("Somente Owner pode adicionar outro administrador.");
        if (role == CompanyRole.User && accessScope != AccessScope.SelectedDatabases)
            throw new ArgumentException(LocalizedText.Select("Usuários padrão devem receber acesso por banco selecionado.", "Standard users must be granted access per selected database."), nameof(request.AccessScope));
        if (role is CompanyRole.Admin or CompanyRole.Owner && accessScope != AccessScope.AllDatabases)
            throw new ArgumentException("Owner e Admin possuem acesso global.", nameof(request.AccessScope));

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

        var company = await _context.Companies.FirstOrDefaultAsync(c => c.Id == request.CompanyId, cancellationToken)
            ?? throw new KeyNotFoundException(LocalizedText.Select("Empresa não encontrada.", "Company not found."));

        var user = await _context.Users.FirstOrDefaultAsync(u => u.Email == request.Email, cancellationToken);
        if (user == null)
        {
            user = User.Create(request.Name, request.Email, _passwordHasher.HashPassword(request.Password), SystemRole.Customer);
            _context.Users.Add(user);
        }

        var existingMember = await _context.CompanyMembers.FirstOrDefaultAsync(m => m.CompanyId == request.CompanyId && m.UserId == user.Id, cancellationToken);
        if (existingMember != null)
            throw new ConflictException(LocalizedText.Select("O usuário já é membro desta companhia.", "The user is already a member of this company."));

        var newMember = new CompanyMember
        {
            CompanyId = request.CompanyId,
            UserId = user.Id,
            Role = role,
            AccessScope = accessScope
        };

        _context.CompanyMembers.Add(newMember);

        if (role == CompanyRole.User && accessScope == AccessScope.SelectedDatabases)
        {
            foreach (var dbId in request.DatabaseIds ?? new List<Guid>())
            {
                _context.DatabaseAccesss.Add(new DatabaseAccess
                {
                    CompanyId = request.CompanyId,
                    UserId = user.Id,
                    DatabaseInstanceId = dbId,
                    Permissions = JsonSerializer.Serialize(permissions)
                });
            }
        }

        _context.AuditLogs.Add(new AuditLog
        {
            CompanyId = request.CompanyId,
            UserId = request.InviterUserId,
            EntityType = "CompanyMember",
            EntityId = newMember.Id,
            Action = "member.create",
            IpAddress = request.RequestIpAddress,
            UserAgent = request.RequestUserAgent,
            Metadata = JsonSerializer.Serialize(new
            {
                TargetUserId = user.Id,
                user.Email,
                Role = role.ToString(),
                AccessScope = accessScope.ToString(),
                DatabaseIds = request.DatabaseIds,
                Permissions = permissions
            })
        });

        await _context.SaveChangesAsync(cancellationToken);

        return new AddMemberResult(newMember.Id);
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
