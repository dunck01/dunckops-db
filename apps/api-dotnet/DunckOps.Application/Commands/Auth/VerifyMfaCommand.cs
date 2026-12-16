using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using OtpNet;

namespace DunckOps.Application.Commands.Auth;

public record VerifyMfaCommand(Guid UserId, string Code, string? UserAgent, string? IpAddress) : IRequest<AuthResultDto>;

public class VerifyMfaCommandHandler : IRequestHandler<VerifyMfaCommand, AuthResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly ITokenService _tokenService;

    public VerifyMfaCommandHandler(IApplicationDbContext context, ITokenService tokenService)
    {
        _context = context;
        _tokenService = tokenService;
    }

    private static string HashToken(string token)
    {
        using var sha256 = SHA256.Create();
        var bytes = sha256.ComputeHash(Encoding.UTF8.GetBytes(token));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public async Task<AuthResultDto> Handle(VerifyMfaCommand request, CancellationToken cancellationToken)
    {
        var user = await _context.Users
            .Include(u => u.Memberships)
                .ThenInclude(m => m.Company)
            .FirstOrDefaultAsync(u => u.Id == request.UserId, cancellationToken);

        if (user == null || string.IsNullOrEmpty(user.MfaSecret))
        {
            throw new BusinessException("MFA não está configurado para este usuário.", "auth.mfa_not_configured");
        }

        var totp = new Totp(Base32Encoding.ToBytes(user.MfaSecret));
        bool isValid = totp.VerifyTotp(request.Code, out long timeStepMatched, new VerificationWindow(previous: 1, future: 1));

        if (!isValid)
        {
            user.RecordFailedLogin(maxAttempts: 5, lockoutMinutesBase: 5);
            _context.Users.Update(user);
            await _context.SaveChangesAsync(cancellationToken);
            throw new BusinessException("Código de autenticação inválido.", "auth.invalid_mfa_code");
        }

        // If it wasn't fully enabled yet (during setup), enable it now
        if (!user.IsMfaEnabled)
        {
            user.EnableMfa(user.MfaSecret);
        }

        user.RecordSuccessfulLogin();

        var membership = user.Memberships.FirstOrDefault(m => m.Company.Status == DunckOps.Domain.Enums.CompanyStatus.Active);
        if (membership == null)
        {
            throw new BusinessException("Usuário não possui empresa ativa.", "auth.user_without_company");
        }

        var refreshToken = _tokenService.GenerateRefreshToken();
        var session = new AuthSession
        {
            UserId = user.Id,
            CompanyId = membership.Company.Id,
            MemberId = membership.Id,
            RefreshTokenHash = HashToken(refreshToken),
            UserAgent = request.UserAgent,
            IpAddress = request.IpAddress,
            ExpiresAt = DateTime.UtcNow.AddDays(30)
        };

        _context.AuthSessions.Add(session);
        _context.Users.Update(user);
        await _context.SaveChangesAsync(cancellationToken);

        var accessToken = _tokenService.GenerateAccessToken(user.Id, membership.Company.Id, membership.Id, session.Id, user.SystemRole);

        return new AuthResultDto(
            AccessToken: accessToken,
            RefreshToken: refreshToken,
            RefreshExpiresAt: session.ExpiresAt,
            User: new UserDto(user.Id, user.Name, user.Email, user.Status.ToString()),
            Company: new CompanyDto(membership.Company.Id, membership.Company.Name, membership.Company.Slug, membership.Company.Status.ToString()),
            Member: new MemberDto(membership.Id, membership.CompanyId, membership.UserId, membership.Role.ToString(), membership.AccessScope.ToString())
        );
    }
}
