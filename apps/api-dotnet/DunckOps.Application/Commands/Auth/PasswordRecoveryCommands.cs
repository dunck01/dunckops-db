using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace DunckOps.Application.Commands.Auth;

// Account recovery without email: only someone with root on the DunckOps server can issue a reset link
// (`docker exec dunckops-api dunckops reset-password <email>`). The link is single-use, short-lived and
// stored only as a SHA-256 hash, so a database dump never holds a usable link.
public static class PasswordRecovery
{
    public static readonly TimeSpan LinkLifetime = TimeSpan.FromMinutes(30);

    public static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
}

public record IssuePasswordResetCommand(string Email, bool DisableMfa) : IRequest<IssuePasswordResetResult>;

public record IssuePasswordResetResult(string Token, DateTime ExpiresAt, string UserName, bool MfaDisabled);

public class IssuePasswordResetCommandHandler : IRequestHandler<IssuePasswordResetCommand, IssuePasswordResetResult>
{
    private readonly IApplicationDbContext _context;

    public IssuePasswordResetCommandHandler(IApplicationDbContext context) => _context = context;

    public async Task<IssuePasswordResetResult> Handle(IssuePasswordResetCommand request, CancellationToken cancellationToken)
    {
        var email = (request.Email ?? string.Empty).Trim().ToLowerInvariant();
        var user = await _context.Users
            .Include(u => u.PasswordResetTokens)
            .Include(u => u.Memberships)
            .FirstOrDefaultAsync(u => u.Email == email, cancellationToken)
            ?? throw new BusinessException(LocalizedText.Select(
                $"Nenhuma conta com o email {email}.", $"No account with email {email}."), "auth.password_reset_user_not_found");

        if (user.Status != UserStatus.Active)
            throw new BusinessException(LocalizedText.Select(
                "Esta conta está desativada. Reative-a antes de redefinir a senha.",
                "This account is disabled. Reactivate it before resetting the password."), "auth.password_reset_user_inactive");

        var now = DateTime.UtcNow;
        // Only the newest link works.
        foreach (var pending in user.PasswordResetTokens.Where(t => t.UsedAt == null))
            pending.UsedAt = now;

        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var expiresAt = now.Add(PasswordRecovery.LinkLifetime);
        // Added through its own set: the entity has a client-set Id, so adding it through the navigation would be
        // tracked as an update of an existing row.
        _context.Users.GetService<ICurrentDbContext>().Context.Set<PasswordResetToken>().Add(new PasswordResetToken
        {
            UserId = user.Id,
            TokenHash = PasswordRecovery.HashToken(token),
            ExpiresAt = expiresAt
        });

        var mfaDisabled = request.DisableMfa && user.IsMfaEnabled;
        if (request.DisableMfa)
            user.DisableMfa();

        _context.AuditLogs.Add(new AuditLog
        {
            CompanyId = user.Memberships.FirstOrDefault(m => m.IsActive)?.CompanyId,
            UserId = user.Id,
            EntityType = "User",
            EntityId = user.Id,
            Action = "auth.password_reset.issued",
            UserAgent = "dunckops-cli",
            Metadata = System.Text.Json.JsonSerializer.Serialize(new { Source = "server-cli", MfaDisabled = mfaDisabled, ExpiresAt = expiresAt })
        });

        await _context.SaveChangesAsync(cancellationToken);
        return new IssuePasswordResetResult(token, expiresAt, user.Name, mfaDisabled);
    }
}

public record ResetPasswordCommand(string Token, string Password, string? IpAddress = null, string? UserAgent = null) : IRequest<bool>;

public class ResetPasswordCommandValidator : AbstractValidator<ResetPasswordCommand>
{
    public ResetPasswordCommandValidator()
    {
        RuleFor(x => x.Token)
            .NotEmpty().WithMessage(_ => LocalizedText.Select("Link de redefinição inválido.", "Invalid reset link."));

        RuleFor(x => x.Password)
            .NotEmpty().WithMessage(_ => LocalizedText.Select("Senha é obrigatória.", "Password is required."))
            .MinimumLength(8).WithMessage(_ => LocalizedText.Select("Senha deve ter pelo menos 8 caracteres.", "Password must contain at least 8 characters."));
    }
}

public class ResetPasswordCommandHandler : IRequestHandler<ResetPasswordCommand, bool>
{
    private readonly IApplicationDbContext _context;
    private readonly IPasswordHasher _passwordHasher;

    public ResetPasswordCommandHandler(IApplicationDbContext context, IPasswordHasher passwordHasher)
    {
        _context = context;
        _passwordHasher = passwordHasher;
    }

    public async Task<bool> Handle(ResetPasswordCommand request, CancellationToken cancellationToken)
    {
        var tokenHash = PasswordRecovery.HashToken(request.Token.Trim());
        var now = DateTime.UtcNow;
        var user = await _context.Users
            .Include(u => u.PasswordResetTokens)
            .Include(u => u.Memberships)
            .FirstOrDefaultAsync(u => u.PasswordResetTokens.Any(t => t.TokenHash == tokenHash), cancellationToken);
        var link = user?.PasswordResetTokens.First(t => t.TokenHash == tokenHash);

        if (user == null || link == null || link.UsedAt != null || link.ExpiresAt <= now || user.Status != UserStatus.Active)
            throw new BusinessException("Link de redefinição inválido ou expirado. Gere um novo no servidor.", "auth.password_reset_invalid");

        foreach (var pending in user.PasswordResetTokens.Where(t => t.UsedAt == null))
            pending.UsedAt = now;

        // UpdatePassword also ends every open session of this account.
        user.UpdatePassword(_passwordHasher.HashPassword(request.Password));
        user.RecordSuccessfulLogin();

        _context.AuditLogs.Add(new AuditLog
        {
            CompanyId = user.Memberships.FirstOrDefault(m => m.IsActive)?.CompanyId,
            UserId = user.Id,
            EntityType = "User",
            EntityId = user.Id,
            Action = "auth.password_reset.completed",
            IpAddress = request.IpAddress,
            UserAgent = request.UserAgent
        });

        await _context.SaveChangesAsync(cancellationToken);
        return true;
    }
}
