using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.Auth;

public record LoginCommand(string Email, string Password, string? UserAgent, string? IpAddress) : IRequest<AuthResultDto>;

public class LoginCommandHandler : IRequestHandler<LoginCommand, AuthResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IPasswordHasher _passwordHasher;
    private readonly ITokenService _tokenService;

    public LoginCommandHandler(IApplicationDbContext context, IPasswordHasher passwordHasher, ITokenService tokenService)
    {
        _context = context;
        _passwordHasher = passwordHasher;
        _tokenService = tokenService;
    }

    private static string HashToken(string token)
    {
        using var sha256 = SHA256.Create();
        var bytes = sha256.ComputeHash(Encoding.UTF8.GetBytes(token));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public async Task<AuthResultDto> Handle(LoginCommand request, CancellationToken cancellationToken)
    {
        var email = request.Email.ToLowerInvariant();
        var user = await _context.Users
            .Include(u => u.Memberships)
                .ThenInclude(m => m.Company)
            .FirstOrDefaultAsync(u => u.Email == email, cancellationToken);

        if (user == null)
        {
            // Retornamos genérico para evitar vazamento de enumeração de e-mail
            throw new BusinessException("Email ou senha incorretos.", "auth.invalid_credentials");
        }

        // 1. Validar Lockout
        if (user.LockedOutUntil.HasValue && user.LockedOutUntil.Value > DateTime.UtcNow)
        {
            throw new BusinessException("Conta temporariamente bloqueada. Tente novamente mais tarde.", "auth.account_locked");
        }

        if (user.Status != DunckOps.Domain.Enums.UserStatus.Active || !_passwordHasher.VerifyPassword(request.Password, user.PasswordHash))
        {
            user.RecordFailedLogin(maxAttempts: 5, lockoutMinutesBase: 5);
            _context.Users.Update(user);
            await _context.SaveChangesAsync(cancellationToken);
            throw new BusinessException("Email ou senha incorretos.", "auth.invalid_credentials");
        }

        // Sucesso na senha, resetar tentativas
        user.RecordSuccessfulLogin();

        var membership = user.Memberships.FirstOrDefault(m => m.IsActive && m.Company.Status == DunckOps.Domain.Enums.CompanyStatus.Active);
        if (membership == null)
        {
            throw new BusinessException("Usuário não possui empresa ativa.", "auth.user_without_company");
        }

        // 2. Validar MFA
        // O MFA passa a ser opcional, ativado apenas se o usuário tiver explicitamente configurado no perfil.
        bool requiresMfaCheck = user.IsMfaEnabled;
        
        if (requiresMfaCheck)
        {
            var mfaToken = _tokenService.GenerateMfaToken(user.Id);
            
            _context.Users.Update(user);
            await _context.SaveChangesAsync(cancellationToken);

            return new AuthResultDto(
                null, null, null, null, null, null,
                RequiresMfa: true,
                MfaToken: mfaToken,
                IsMfaConfigured: user.IsMfaEnabled
            );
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
