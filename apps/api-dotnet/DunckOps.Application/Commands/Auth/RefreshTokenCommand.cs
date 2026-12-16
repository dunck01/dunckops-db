using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.Auth;

public record RefreshTokenCommand(string RefreshToken, string? UserAgent, string? IpAddress) : IRequest<AuthResultDto>;

public class RefreshTokenCommandHandler : IRequestHandler<RefreshTokenCommand, AuthResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly ITokenService _tokenService;

    public RefreshTokenCommandHandler(IApplicationDbContext context, ITokenService tokenService)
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

    public async Task<AuthResultDto> Handle(RefreshTokenCommand request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(request.RefreshToken))
        {
            return new AuthResultDto(null, null, null, null, null, null, Success: false, ErrorMessage: "Refresh token is missing");
        }

        var hashedToken = HashToken(request.RefreshToken);

        var session = await _context.AuthSessions
            .Include(s => s.User)
            .Include(s => s.Company)
            .Include(s => s.Member)
            .FirstOrDefaultAsync(s => s.RefreshTokenHash == hashedToken && s.RevokedAt == null && s.ExpiresAt > DateTime.UtcNow, cancellationToken);

        if (session == null)
        {
            return new AuthResultDto(null, null, null, null, null, null, Success: false, ErrorMessage: "Invalid or expired session");
        }

        var user = session.User;
        if (user == null || user.Status != UserStatus.Active)
        {
            return new AuthResultDto(null, null, null, null, null, null, Success: false, ErrorMessage: "User is inactive or not found");
        }

        var company = session.Company;
        if (company == null || company.Status != CompanyStatus.Active)
        {
            return new AuthResultDto(null, null, null, null, null, null, Success: false, ErrorMessage: "Company is inactive or not found");
        }

        var member = session.Member;
        if (member == null)
        {
            return new AuthResultDto(null, null, null, null, null, null, Success: false, ErrorMessage: "Membership is inactive or not found");
        }

        // Revoga a sessão antiga
        session.RevokedAt = DateTime.UtcNow;
        _context.AuthSessions.Update(session);

        // Cria uma nova sessão rotacionada
        var newRefreshToken = _tokenService.GenerateRefreshToken();
        var newSession = new AuthSession
        {
            UserId = user.Id,
            CompanyId = company.Id,
            MemberId = member.Id,
            RefreshTokenHash = HashToken(newRefreshToken),
            UserAgent = request.UserAgent,
            IpAddress = request.IpAddress,
            ExpiresAt = DateTime.UtcNow.AddDays(30),
            RotatedFromId = session.Id
        };

        _context.AuthSessions.Add(newSession);
        await _context.SaveChangesAsync(cancellationToken);

        var newAccessToken = _tokenService.GenerateAccessToken(user.Id, company.Id, member.Id, newSession.Id, user.SystemRole);

        return new AuthResultDto(
            AccessToken: newAccessToken,
            RefreshToken: newRefreshToken,
            RefreshExpiresAt: newSession.ExpiresAt,
            User: new UserDto(user.Id, user.Name, user.Email, user.Status.ToString()),
            Company: new CompanyDto(company.Id, company.Name, company.Slug, company.Status.ToString()),
            Member: new MemberDto(member.Id, member.CompanyId, member.UserId, member.Role.ToString(), member.AccessScope.ToString())
        );
    }
}
