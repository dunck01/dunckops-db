using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Commands.Identity;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DunckOps.Application.Commands.Auth;

public record AcceptInviteCommand(string Token, string Password, string? IpAddress = null, string? UserAgent = null) : IRequest<AcceptInviteResult>;

public record AcceptInviteResult(bool Success, string? ErrorMessage = null);

public class AcceptInviteCommandHandler : IRequestHandler<AcceptInviteCommand, AcceptInviteResult>
{
    private readonly IApplicationDbContext _context;
    private readonly ILogger<AcceptInviteCommandHandler> _logger;

    public AcceptInviteCommandHandler(IApplicationDbContext context, ILogger<AcceptInviteCommandHandler> logger)
    {
        _context = context;
        _logger = logger;
    }

    public async Task<AcceptInviteResult> Handle(AcceptInviteCommand request, CancellationToken cancellationToken)
    {
        var tokenHash = Convert.ToBase64String(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(request.Token))
        );

        var invite = await _context.UserInvites
            .Include(i => i.Company)
            .FirstOrDefaultAsync(i => i.TokenHash == tokenHash, cancellationToken);

        if (invite == null)
            throw new BusinessException("Convite inválido ou expirado.", "auth.invite_invalid");

        if (invite.IsExpired())
            throw new BusinessException("Este convite expirou. Solicite um novo convite.", "auth.invite_expired");

        if (invite.IsAccepted())
            throw new BusinessException("Este convite já foi aceito.", "auth.invite_already_accepted");

        var databaseAccess = string.IsNullOrWhiteSpace(invite.DatabaseAccessJson)
            ? new List<DatabaseAccessInput>()
            : System.Text.Json.JsonSerializer.Deserialize<List<DatabaseAccessInput>>(invite.DatabaseAccessJson)
                ?? new List<DatabaseAccessInput>();
        var invitedDatabaseIds = databaseAccess.Select(grant => grant.DatabaseInstanceId).Distinct().ToList();
        var validDatabaseCount = invitedDatabaseIds.Count == 0 ? 0 : await _context.DatabaseInstances
            .CountAsync(database => database.CompanyId == invite.CompanyId && invitedDatabaseIds.Contains(database.Id), cancellationToken);
        if (validDatabaseCount != invitedDatabaseIds.Count)
            throw new BusinessException("Um banco concedido no convite não está mais disponível.", "auth.invite_grant_invalid");

        // Create or reuse existing user
        var existingUser = await _context.Users
            .FirstOrDefaultAsync(u => u.Email == invite.Email, cancellationToken);

        User user;
        if (existingUser != null)
        {
            user = existingUser;
        }
        else
        {
            var passwordHash = BCrypt.Net.BCrypt.HashPassword(request.Password);
            user = User.Create(invite.Name, invite.Email, passwordHash);
            _context.Users.Add(user);
        }

        await _context.SaveChangesAsync(cancellationToken);

        // Add as company member
        var alreadyMember = await _context.CompanyMembers
            .AnyAsync(m => m.CompanyId == invite.CompanyId && m.UserId == user.Id, cancellationToken);

        if (!alreadyMember)
        {
            var member = new CompanyMember
            {
                CompanyId = invite.CompanyId,
                UserId = user.Id,
                Role = invite.Role,
                AccessScope = invite.Role is CompanyRole.Owner or CompanyRole.Admin
                    ? AccessScope.AllDatabases
                    : AccessScope.SelectedDatabases
            };
            _context.CompanyMembers.Add(member);
            if (invite.Role == CompanyRole.User)
            {
                _context.DatabaseAccesss.AddRange(databaseAccess.Select(grant => new DatabaseAccess
                {
                    CompanyId = invite.CompanyId,
                    UserId = user.Id,
                    DatabaseInstanceId = grant.DatabaseInstanceId,
                    Permissions = System.Text.Json.JsonSerializer.Serialize(grant.Permissions)
                }));
            }
            _context.AuditLogs.Add(new AuditLog
            {
                CompanyId = invite.CompanyId,
                UserId = user.Id,
                EntityType = "CompanyMember",
                EntityId = member.Id,
                Action = "member.invite.accepted",
                IpAddress = request.IpAddress,
                UserAgent = request.UserAgent,
                Metadata = System.Text.Json.JsonSerializer.Serialize(new
                {
                    TargetUserId = user.Id,
                    invite.Email,
                    Role = invite.Role.ToString(),
                    AccessScope = AccessScope.SelectedDatabases.ToString()
                })
            });
        }

        invite.AcceptedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Invite accepted for {Email} (Company: {CompanyId})", invite.Email, invite.CompanyId);

        return new AcceptInviteResult(true);
    }
}
