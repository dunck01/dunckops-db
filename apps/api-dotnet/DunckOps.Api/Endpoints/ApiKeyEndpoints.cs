using System.Security.Cryptography;
using DunckOps.Api.Services;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Api.Endpoints;

// API tokens for automation and CI. Only admins manage them, only from a browser session (a token cannot mint tokens).
// The secret is shown once at creation; only its SHA-256 is stored.
public class ApiKeyEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/api-keys").RequireAuthorization().WithTags("API keys");

        group.MapGet("/", async (HttpContext context, ApplicationDbContext db, IAuthorizationService authorization, CancellationToken ct) =>
        {
            var (companyId, _) = await RequireAdminSessionAsync(context, authorization, ct);
            var keys = await db.ApiKeys.AsNoTracking().Where(k => k.CompanyId == companyId).OrderByDescending(k => k.CreatedAt)
                .Select(k => new { k.Id, k.Name, prefix = ApiKeyAuthenticationHandler.TokenPrefix + k.Prefix, role = k.Role.ToString().ToLowerInvariant(),
                    status = k.RevokedAt != null || k.Status == ApiKeyStatus.Revoked ? "revoked" : k.ExpiresAt != null && k.ExpiresAt <= DateTime.UtcNow ? "expired" : "active",
                    k.CreatedAt, k.LastUsedAt, k.ExpiresAt })
                .ToListAsync(ct);
            return Results.Ok(keys);
        });

        group.MapPost("/", async (CreateApiKeyRequest request, HttpContext context, ApplicationDbContext db, IAuthorizationService authorization, CancellationToken ct) =>
        {
            var (companyId, userId) = await RequireAdminSessionAsync(context, authorization, ct);
            var name = request.Name?.Trim() ?? "";
            if (name.Length is < 1 or > 100)
                return Problem(LocalizedText.Select("Informe um nome de até 100 caracteres.", "Enter a name up to 100 characters."), "api_key.name_invalid");
            if (!Enum.TryParse<CompanyRole>(request.Role, true, out var role) || !Enum.IsDefined(role) ||
                role == CompanyRole.Owner && !await authorization.HasRoleAtLeastAsync(companyId, userId, "owner", ct))
                return Problem(LocalizedText.Select("Papel inválido para este token.", "Invalid role for this token."), "api_key.role_invalid");
            if (request.ExpiresInDays is < 1 or > 3650)
                return Problem(LocalizedText.Select("A validade deve ficar entre 1 e 3650 dias.", "Expiry must be between 1 and 3650 days."), "api_key.expiry_invalid");
            var prefix = Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
            var token = $"{ApiKeyAuthenticationHandler.TokenPrefix}{prefix}_{Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', 'x').Replace('_', 'y')}";
            var key = new ApiKey
            {
                CompanyId = companyId, Name = name, Prefix = prefix, KeyHash = ApiKeyAuthenticationHandler.Hash(token), Role = role,
                Status = ApiKeyStatus.Active, CreatedByUserId = userId,
                ExpiresAt = request.ExpiresInDays is { } days ? DateTime.UtcNow.AddDays(days) : null
            };
            db.ApiKeys.Add(key);
            db.AuditLogs.Add(new AuditLog { CompanyId = companyId, UserId = userId, Action = "api_key.created", EntityType = "ApiKey", EntityId = key.Id,
                Metadata = System.Text.Json.JsonSerializer.Serialize(new { name, role = role.ToString(), prefix }) });
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { key.Id, token, prefix = ApiKeyAuthenticationHandler.TokenPrefix + prefix });
        }).RequireRateLimiting("sensitive");

        group.MapPost("/{id:guid}/revoke", async (Guid id, HttpContext context, ApplicationDbContext db, IAuthorizationService authorization, CancellationToken ct) =>
        {
            var (companyId, userId) = await RequireAdminSessionAsync(context, authorization, ct);
            var key = await db.ApiKeys.SingleOrDefaultAsync(k => k.Id == id && k.CompanyId == companyId, ct);
            if (key is null) return Results.NotFound();
            key.Status = ApiKeyStatus.Revoked;
            key.RevokedAt ??= DateTime.UtcNow;
            key.MarkAsUpdated();
            db.AuditLogs.Add(new AuditLog { CompanyId = companyId, UserId = userId, Action = "api_key.revoked", EntityType = "ApiKey", EntityId = key.Id });
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireRateLimiting("sensitive");
    }

    private static async Task<(Guid CompanyId, Guid UserId)> RequireAdminSessionAsync(HttpContext context, IAuthorizationService authorization, CancellationToken ct)
    {
        var companyId = EndpointClaims.GetCompanyId(context);
        var userId = EndpointClaims.GetUserId(context);
        if (context.User.FindFirst("apiKeyId") is not null || !await authorization.HasRoleAtLeastAsync(companyId, userId, "admin", ct))
            throw new DunckOps.Application.Common.Exceptions.ForbiddenException();
        return (companyId, userId);
    }

    private static IResult Problem(string detail, string code) => Results.Json(new { detail, code }, statusCode: StatusCodes.Status400BadRequest);
}

public record CreateApiKeyRequest(string? Name, string? Role, int? ExpiresInDays);
