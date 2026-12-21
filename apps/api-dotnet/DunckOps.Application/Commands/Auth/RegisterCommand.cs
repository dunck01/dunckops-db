using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.Auth;

// SystemRole: the installation's first owner (setup) is also the server administrator, who sees the server's own
// containers and services outside DunckOps; owners of any other organization stay Customer.
public record RegisterCommand(string CompanyName, string AdminName, string AdminEmail, string AdminPassword, string? Phone = null,
    DunckOps.Domain.Enums.SystemRole SystemRole = DunckOps.Domain.Enums.SystemRole.Customer) : IRequest<AuthResultDto>;

public record AuthResultDto(
    string? AccessToken, 
    string? RefreshToken, 
    DateTime? RefreshExpiresAt, 
    UserDto? User, 
    CompanyDto? Company, 
    MemberDto? Member, 
    bool RequiresMfa = false, 
    string? MfaToken = null, 
    bool IsMfaConfigured = false,
    bool Success = true,
    string? ErrorMessage = null
);

public record UserDto(Guid Id, string Name, string Email, string Status);
public record CompanyDto(Guid Id, string Name, string Slug, string Status);
public record MemberDto(Guid Id, Guid CompanyId, Guid UserId, string Role, string AccessScope);

public class RegisterCommandHandler : IRequestHandler<RegisterCommand, AuthResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IPasswordHasher _passwordHasher;
    private readonly ITokenService _tokenService;

    public RegisterCommandHandler(IApplicationDbContext context, IPasswordHasher passwordHasher, ITokenService tokenService)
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

    public async Task<AuthResultDto> Handle(RegisterCommand request, CancellationToken cancellationToken)
    {
        var email = request.AdminEmail.ToLowerInvariant();
        var existingUser = await _context.Users.AnyAsync(u => u.Email == email, cancellationToken);
        if (existingUser)
        {
            throw new ConflictException("Este e-mail já está cadastrado.", "auth.email_already_registered");
        }

        var slug = request.CompanyName.ToLowerInvariant().Replace(" ", "-");

        var company = new Company
        {
            Name = request.CompanyName,
            Slug = slug,
            Status = DunckOps.Domain.Enums.CompanyStatus.Active
        };

        var user = User.Create(
            name: request.AdminName,
            email: email,
            passwordHash: _passwordHasher.HashPassword(request.AdminPassword),
            systemRole: request.SystemRole
        );

        var member = new CompanyMember
        {
            CompanyId = company.Id,
            UserId = user.Id,
            Role = DunckOps.Domain.Enums.CompanyRole.Owner,
            AccessScope = DunckOps.Domain.Enums.AccessScope.AllDatabases
        };

        var refreshToken = _tokenService.GenerateRefreshToken();
        var session = new AuthSession
        {
            UserId = user.Id,
            CompanyId = company.Id,
            MemberId = member.Id,
            RefreshTokenHash = HashToken(refreshToken),
            ExpiresAt = DateTime.UtcNow.AddDays(30)
        };

        _context.Companies.Add(company);
        _context.Users.Add(user);
        _context.CompanyMembers.Add(member);
        _context.AuthSessions.Add(session);

        await _context.SaveChangesAsync(cancellationToken);

        var accessToken = _tokenService.GenerateAccessToken(user.Id, company.Id, member.Id, session.Id, user.SystemRole);

        return new AuthResultDto(
            AccessToken: accessToken,
            RefreshToken: refreshToken,
            RefreshExpiresAt: session.ExpiresAt,
            User: new UserDto(user.Id, user.Name, user.Email, user.Status.ToString()),
            Company: new CompanyDto(company.Id, company.Name, company.Slug, company.Status.ToString()),
            Member: new MemberDto(member.Id, member.CompanyId, member.UserId, member.Role.ToString(), member.AccessScope.ToString())
        );
    }
}
