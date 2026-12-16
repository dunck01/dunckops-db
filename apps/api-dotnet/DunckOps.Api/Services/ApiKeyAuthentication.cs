using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Enums;
using DunckOps.Infrastructure.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DunckOps.Api.Services;

// API tokens: "Authorization: Bearer dko_<12 hex prefix>_<secret>". Only the SHA-256 of the whole token is stored.
// The token acts as the member who created it, with actions capped at the token's role; no session, no cookie, no CSRF.
public sealed class ApiKeyAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
    UrlEncoder encoder, ApplicationDbContext db) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "ApiKey";
    public const string TokenPrefix = "dko_";

    public static bool IsApiKeyRequest(HttpRequest request) =>
        request.Headers.Authorization.ToString().StartsWith("Bearer " + TokenPrefix, StringComparison.Ordinal);

    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!IsApiKeyRequest(Request)) return AuthenticateResult.NoResult();
        var token = Request.Headers.Authorization.ToString()["Bearer ".Length..].Trim();
        var parts = token.Split('_');
        if (parts.Length != 3 || parts[1].Length != 12 || parts[2].Length < 32 || token.Length > 128)
            return AuthenticateResult.Fail("api_key.invalid");
        var prefix = parts[1];
        var now = DateTime.UtcNow;
        var key = await db.ApiKeys.AsNoTracking().SingleOrDefaultAsync(k => k.Prefix == prefix, Context.RequestAborted);
        if (key is null || key.Status != ApiKeyStatus.Active || key.RevokedAt != null || key.ExpiresAt <= now || key.CreatedByUserId is not { } userId ||
            !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(token)), Encoding.ASCII.GetBytes(key.KeyHash ?? "")))
            return AuthenticateResult.Fail("api_key.invalid");
        var member = await db.CompanyMembers.AsNoTracking()
            .Where(m => m.CompanyId == key.CompanyId && m.UserId == userId && m.IsActive && m.User.IsActive &&
                m.User.Status == UserStatus.Active && m.Company.Status == CompanyStatus.Active)
            .Select(m => new { m.Id }).SingleOrDefaultAsync(Context.RequestAborted);
        if (member is null) return AuthenticateResult.Fail("api_key.owner_inactive");
        if (key.LastUsedAt is null || key.LastUsedAt < now.AddMinutes(-5))
            await db.ApiKeys.Where(k => k.Id == key.Id).ExecuteUpdateAsync(s => s.SetProperty(k => k.LastUsedAt, (DateTime?)now), Context.RequestAborted);
        var identity = new ClaimsIdentity([
            new Claim("userId", userId.ToString()), new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim("companyId", key.CompanyId.ToString()), new Claim("memberId", member.Id.ToString()),
            new Claim("apiKeyId", key.Id.ToString()), new Claim("apiKeyRole", key.Role.ToString())
        ], SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }
}

public sealed class HttpApiKeyScope(IHttpContextAccessor accessor) : IApiKeyScope
{
    public CompanyRole? RoleCap => Enum.TryParse<CompanyRole>(accessor.HttpContext?.User.FindFirst("apiKeyRole")?.Value, out var role) ? role : null;
}
