using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Common.Security;
using DunckOps.Application.Commands.Identity;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Application.Commands.Auth;

public record InviteUserCommand(
    Guid CompanyId,
    Guid InvitedByUserId,
    string Email,
    string Name,
    DunckOps.Domain.Enums.CompanyRole Role,
    string? IpAddress = null,
    string? UserAgent = null,
    List<DatabaseAccessInput>? DatabaseAccess = null
) : IRequest<InviteUserResult>, IAuditableCommand
{
    public string ActionName => "member.invite";
    public string EntityType => "Company";
    public Guid? EntityId => CompanyId;
    string? IAuditableCommand.IpAddress => IpAddress;
    string? IAuditableCommand.UserAgent => UserAgent;
    public object AuditMetadata => new { Email, Role };
}

public record InviteUserResult(string Token, DateTime ExpiresAt);

public class InviteUserCommandHandler : IRequestHandler<InviteUserCommand, InviteUserResult>
{
    private readonly IApplicationDbContext _context;
    private readonly ILogger<InviteUserCommandHandler> _logger;

    public InviteUserCommandHandler(IApplicationDbContext context, ILogger<InviteUserCommandHandler> logger)
    {
        _context = context;
        _logger = logger;
    }

    public async Task<InviteUserResult> Handle(InviteUserCommand request, CancellationToken cancellationToken)
    {
        var inviter = await _context.CompanyMembers
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.CompanyId == request.CompanyId && m.UserId == request.InvitedByUserId, cancellationToken);
        if (inviter == null || inviter.Role is not (CompanyRole.Owner or CompanyRole.Admin))
            throw new ForbiddenException("Apenas Owner/Admin podem convidar membros.");
        if (inviter.Role == CompanyRole.Admin && request.Role is (CompanyRole.Admin or CompanyRole.Owner))
            throw new ForbiddenException("Somente Owner pode convidar outro administrador.");
        if (request.Role is not (CompanyRole.Owner or CompanyRole.Admin or CompanyRole.User))
            throw new BusinessException("Convites aceitam apenas Owner, Admin ou User.");

        var databaseAccess = request.DatabaseAccess ?? new List<DatabaseAccessInput>();
        if (request.Role != CompanyRole.User && databaseAccess.Count > 0)
            throw new BusinessException(LocalizedText.Select("Grants por banco são exclusivos de usuários padrão.", "Per-database grants apply only to standard users."));
        if (databaseAccess.Select(grant => grant.DatabaseInstanceId).Distinct().Count() != databaseAccess.Count)
            throw new BusinessException(LocalizedText.Select("Convite contém bancos duplicados.", "The invitation contains duplicate databases."));

        var databaseIds = databaseAccess.Select(grant => grant.DatabaseInstanceId).ToList();
        var validDatabaseCount = databaseIds.Count == 0 ? 0 : await _context.DatabaseInstances
            .CountAsync(database => database.CompanyId == request.CompanyId && databaseIds.Contains(database.Id), cancellationToken);
        if (validDatabaseCount != databaseIds.Count)
            throw new BusinessException(LocalizedText.Select("Todos os bancos do convite devem pertencer à empresa.", "All databases in the invitation must belong to the company."));

        var normalizedDatabaseAccess = new List<DatabaseAccessInput>();
        foreach (var grant in databaseAccess)
        {
            if (grant.Permissions == null)
                throw new BusinessException(LocalizedText.Select("Convite contém lista de permissões inválida.", "The invitation contains an invalid permission list."));

            var normalized = grant.Permissions.Select(NormalizePermission).ToArray();
            if (normalized.Any(permission => permission == null || !DatabasePermissionCatalog.IsGrantable(permission)) ||
                normalized.Distinct().Count() != normalized.Length)
                throw new BusinessException(LocalizedText.Select("Convite contém permissão inválida ou duplicada.", "The invitation contains an invalid or duplicate permission."));
            var permissions = normalized.Select(permission => permission!).ToList();
            if (permissions.Count > 0 && !permissions.Contains(PermissionNames.DatabaseView, StringComparer.Ordinal))
                permissions.Insert(0, PermissionNames.DatabaseView);
            normalizedDatabaseAccess.Add(new DatabaseAccessInput(
                grant.DatabaseInstanceId,
                permissions.ToArray()));
        }

        var company = await _context.Companies.FirstOrDefaultAsync(c => c.Id == request.CompanyId, cancellationToken);

        // Check if email is already a member
        var existingUser = await _context.Users
            .FirstOrDefaultAsync(u => u.Email == request.Email.ToLower(), cancellationToken);

        if (existingUser != null)
        {
            var alreadyMember = await _context.CompanyMembers
                .AnyAsync(m => m.CompanyId == request.CompanyId && m.UserId == existingUser.Id, cancellationToken);

            if (alreadyMember)
                throw new InvalidOperationException("User is already a member of this company.");
        }

        // Revoke any previous pending invites for this email/company
        var existingInvites = await _context.UserInvites
            .Where(i => i.CompanyId == request.CompanyId && i.Email == request.Email && i.AcceptedAt == null)
            .ToListAsync(cancellationToken);

        _context.UserInvites.RemoveRange(existingInvites);

        // Generate secure random token
        var rawToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
        var tokenHash = Convert.ToBase64String(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(rawToken))
        );

        var expiresAt = DateTime.UtcNow.AddHours(72);

        var invite = new UserInvite
        {
            CompanyId = request.CompanyId,
            InvitedByUserId = request.InvitedByUserId,
            Email = request.Email.ToLower(),
            Name = request.Name,
            Role = request.Role,
            DatabaseAccessJson = request.Role == CompanyRole.User
                ? System.Text.Json.JsonSerializer.Serialize(normalizedDatabaseAccess)
                : null,
            TokenHash = tokenHash,
            ExpiresAt = expiresAt
        };

        _context.UserInvites.Add(invite);
        _context.AuditLogs.Add(new AuditLog
        {
            CompanyId = request.CompanyId,
            UserId = request.InvitedByUserId,
            EntityType = "UserInvite",
            EntityId = invite.Id,
            Action = "member.invite",
            IpAddress = request.IpAddress,
            UserAgent = request.UserAgent,
            Metadata = System.Text.Json.JsonSerializer.Serialize(new
            {
                invite.Email,
                Role = invite.Role.ToString(),
                invite.ExpiresAt
            })
        });
        await _context.SaveChangesAsync(cancellationToken);

        // In production, here we would dispatch an email via IEmailService
        _logger.LogInformation(
            "Invite created for {Email} (Company: {CompanyId}).",
            request.Email, request.CompanyId);

        return new InviteUserResult(rawToken, expiresAt);
    }

    private static string? NormalizePermission(string? permission) => permission?.Trim().ToLowerInvariant() switch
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
