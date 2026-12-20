using System;
using System.Linq;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Commands.Auth;
using MediatR;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using DunckOps.Api.Helpers;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Api.Endpoints;

public class AuthEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/auth").WithTags("Auth");

        group.MapPost("/register", async (RegisterRequest request, IMediator mediator, HttpContext context) =>
        {
            var command = new BootstrapOwnerCommand(
                CompanyName: request.CompanyName,
                AdminName: request.AdminName,
                AdminEmail: request.AdminEmail,
                AdminPassword: request.AdminPassword,
                Phone: request.Phone,
                SetupToken: request.SetupToken
            );

            var result = await mediator.Send(command, context.RequestAborted);

            SetAuthCookies(context, result.AccessToken!, result.RefreshToken!, result.RefreshExpiresAt!.Value);

            return Results.Created("", new
            {
                success = true,
                user = result.User,
                company = result.Company,
                member = result.Member
            });
        }).AllowAnonymous().RequireRateLimiting("auth");

        group.MapPost("/login", async (LoginRequest request, IMediator mediator, HttpContext context) =>
        {
            var command = new LoginCommand(
                Email: request.Email,
                Password: request.Password,
                UserAgent: context.Request.Headers.UserAgent.ToString(),
                IpAddress: context.Connection.RemoteIpAddress?.ToString()
            );

            var result = await mediator.Send(command);

            if (result.RequiresMfa)
            {
                return Results.Ok(new
                {
                    success = true,
                    requiresMfa = true,
                    mfaToken = result.MfaToken,
                    isMfaConfigured = result.IsMfaConfigured
                });
            }

            SetAuthCookies(context, result.AccessToken!, result.RefreshToken!, result.RefreshExpiresAt!.Value);

            return Results.Ok(new
            {
                success = true,
                requiresMfa = false,
                user = result.User,
                company = result.Company,
                member = result.Member
            });
        }).AllowAnonymous().RequireRateLimiting("auth");

        group.MapPost("/mfa/setup", async (HttpContext context, IMediator mediator) =>
        {
            var userIdClaim = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            var isMfaPending = context.User.FindFirst("mfa_pending")?.Value == "true";
            
            if (userIdClaim == null || !isMfaPending)
            {
                throw new UnauthorizedException("Token MFA inválido ou expirado.", "auth.mfa_token_invalid");
            }

            var command = new SetupMfaCommand(Guid.Parse(userIdClaim));
            var result = await mediator.Send(command);

            return Results.Ok(new { success = true, secretKey = result.SecretKey, qrCodeUri = result.QrCodeUri });
        }).RequireAuthorization(); // Requires the mfaToken to be sent as Bearer Token

        group.MapPost("/mfa/verify", async (VerifyMfaRequest request, HttpContext context, IMediator mediator) =>
        {
            var userIdClaim = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            var isMfaPending = context.User.FindFirst("mfa_pending")?.Value == "true";

            if (userIdClaim == null || !isMfaPending)
            {
                throw new UnauthorizedException("Token MFA inválido ou expirado.", "auth.mfa_token_invalid");
            }

            var command = new VerifyMfaCommand(
                UserId: Guid.Parse(userIdClaim),
                Code: request.Code,
                UserAgent: context.Request.Headers.UserAgent.ToString(),
                IpAddress: context.Connection.RemoteIpAddress?.ToString()
            );

            var result = await mediator.Send(command);

            SetAuthCookies(context, result.AccessToken!, result.RefreshToken!, result.RefreshExpiresAt!.Value);

            return Results.Ok(new
            {
                success = true,
                requiresMfa = false,
                user = result.User,
                company = result.Company,
                member = result.Member
            });
        }).RequireAuthorization();
        
        group.MapPost("/logout", (HttpContext context) =>
        {
            // Simple logout, clears cookies
            context.Response.Cookies.Delete("dcp_access_token");
            context.Response.Cookies.Delete("dcp_refresh_token");
            return Results.Ok(new { success = true });
        }).RequireAuthorization();

        group.MapPost("/refresh", async (HttpContext context, IMediator mediator) =>
        {
            if (!context.Request.Cookies.TryGetValue("dcp_refresh_token", out var refreshToken) || string.IsNullOrEmpty(refreshToken))
            {
                return UnauthorizedProblem(context, "Sessão expirada. Faça login novamente.", "auth.refresh_token_missing");
            }

            var command = new RefreshTokenCommand(
                RefreshToken: refreshToken,
                UserAgent: context.Request.Headers.UserAgent.ToString(),
                IpAddress: context.Connection.RemoteIpAddress?.ToString()
            );

            var result = await mediator.Send(command);

            if (!result.Success)
            {
                context.Response.Cookies.Delete("dcp_access_token");
                context.Response.Cookies.Delete("dcp_refresh_token");
                return UnauthorizedProblem(context, "Sessão expirada. Faça login novamente.", "auth.refresh_token_invalid");
            }

            SetAuthCookies(context, result.AccessToken!, result.RefreshToken!, result.RefreshExpiresAt!.Value);

            return Results.Ok(new
            {
                success = true,
                user = result.User,
                company = result.Company,
                member = result.Member
            });
        }).AllowAnonymous().RequireRateLimiting("auth");

        group.MapPost("/revoke-all", async (HttpContext context, DunckOps.Application.Interfaces.IApplicationDbContext dbContext) =>
        {
            var userIdClaim = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            if (userIdClaim == null || !Guid.TryParse(userIdClaim, out Guid userId))
            {
                throw new UnauthorizedException();
            }

            var user = await dbContext.Users.FindAsync(new object[] { userId });
            if (user == null)
            {
                throw new NotFoundException(LocalizedText.Select("Usuário não encontrado.", "User not found."), "auth.user_not_found");
            }

            user.RevokeAllSessions();
            dbContext.Users.Update(user);
            await dbContext.SaveChangesAsync(context.RequestAborted);

            context.Response.Cookies.Delete("dcp_access_token");
            context.Response.Cookies.Delete("dcp_refresh_token");

            return Results.Ok(new { success = true, message = "All sessions revoked successfully" });
        }).RequireAuthorization().DenyApiKeys();

        group.MapGet("/me", async (HttpContext context, IMediator mediator) =>
        {
            var userIdClaim = context.User.FindFirst("userId")?.Value;
            var companyIdClaim = context.User.FindFirst("companyId")?.Value;
            var memberIdClaim = context.User.FindFirst("memberId")?.Value;

            if (userIdClaim == null || companyIdClaim == null || memberIdClaim == null)
            {
                if (!context.Request.Cookies.ContainsKey("dcp_refresh_token"))
                {
                    return Results.Ok(new { user = (object?)null, company = (object?)null, member = (object?)null, authType = "anonymous" });
                }
                throw new UnauthorizedException();
            }

            var query = new DunckOps.Application.Queries.Auth.GetMeQuery(
                Guid.Parse(userIdClaim),
                Guid.Parse(companyIdClaim),
                Guid.Parse(memberIdClaim)
            );

            try
            {
                var result = await mediator.Send(query);
                return Results.Ok(result);
            }
            catch (UnauthorizedAccessException)
            {
                if (!context.Request.Cookies.ContainsKey("dcp_refresh_token"))
                {
                    return Results.Ok(new { user = (object?)null, company = (object?)null, member = (object?)null, authType = "anonymous" });
                }
                throw new UnauthorizedException("Sessão inválida ou expirada.", "auth.session_invalid");
            }
        });

        // Gera um CSRF token para o frontend incluir nos headers de requisições mutantes (POST/PUT/DELETE)
        group.MapGet("/csrf-token", (IAntiforgery antiforgery, HttpContext context) =>
        {
            var tokens = antiforgery.GetAndStoreTokens(context);
            return Results.Ok(new { csrfToken = tokens.RequestToken });
        }).RequireAuthorization();

        // Invite flow
        group.MapPost("/invite", async (InviteRequest request, HttpContext context, IMediator mediator) =>
        {
            var userIdStr = context.User.FindFirst("userId")?.Value;
            var companyIdStr = context.User.FindFirst("companyId")?.Value;
            if (!Guid.TryParse(userIdStr, out var userId) || !Guid.TryParse(companyIdStr, out var companyId))
                throw new UnauthorizedException();

            var command = new InviteUserCommand(
                companyId,
                userId,
                request.Email,
                request.Name,
                request.Role,
                context.Connection.RemoteIpAddress?.ToString(),
                context.Request.Headers.UserAgent.ToString(),
                request.DatabaseAccess);
            var result = await mediator.Send(command);
            return Results.Ok(new { success = true, expiresAt = result.ExpiresAt });
        }).RequireAuthorization().DenyApiKeys();

        group.MapPost("/accept-invite", async (AcceptInviteRequest request, IMediator mediator, HttpContext context) =>
        {
            var command = new AcceptInviteCommand(
                request.Token,
                request.Password,
                context.Connection.RemoteIpAddress?.ToString(),
                context.Request.Headers.UserAgent.ToString());
            await mediator.Send(command);
            return Results.Ok(new { success = true });
        }).AllowAnonymous().RequireRateLimiting("auth");

        // Consumes a single-use link issued on the server (`dunckops reset-password <email>`).
        group.MapPost("/reset-password", async (ResetPasswordRequest request, IMediator mediator, HttpContext context) =>
        {
            var command = new ResetPasswordCommand(
                request.Token ?? string.Empty,
                request.Password ?? string.Empty,
                context.Connection.RemoteIpAddress?.ToString(),
                context.Request.Headers.UserAgent.ToString());
            await mediator.Send(command);
            return Results.Ok(new { success = true });
        }).AllowAnonymous().RequireRateLimiting("auth");
    }

    private static void SetAuthCookies(HttpContext context, string accessToken, string refreshToken, DateTime refreshExpiresAt)
    {
        var isHttps = context.Request.IsHttps;

        var accessOptions = new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Strict,
            Secure = isHttps,
            Path = "/",
            MaxAge = TimeSpan.FromMinutes(15)
        };
        context.Response.Cookies.Append("dcp_access_token", accessToken, accessOptions);

        var refreshOptions = new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Strict,
            Secure = isHttps,
            Path = "/",
            Expires = refreshExpiresAt
        };
        context.Response.Cookies.Append("dcp_refresh_token", refreshToken, refreshOptions);
    }

    private static IResult UnauthorizedProblem(HttpContext context, string detail, string code)
    {
        var problemDetails = new ProblemDetails
        {
            Status = StatusCodes.Status401Unauthorized,
            Title = ErrorLocalization.Title("Não autorizado"),
            Detail = ErrorLocalization.Detail(code, detail),
            Type = "https://httpstatuses.com/401"
        };

        problemDetails.Extensions["traceId"] = context.TraceIdentifier;
        problemDetails.Extensions["code"] = code;

        return Results.Json(problemDetails, statusCode: StatusCodes.Status401Unauthorized, contentType: "application/problem+json");
    }
}

public record RegisterRequest(string CompanyName, string AdminName, string AdminEmail, string AdminPassword, string? Phone = null, string? SetupToken = null);
public record LoginRequest(string Email, string Password);
public record VerifyMfaRequest(string Code);
public record InviteRequest(
    string Email,
    string Name,
    DunckOps.Domain.Enums.CompanyRole Role,
    System.Collections.Generic.List<DunckOps.Application.Commands.Identity.DatabaseAccessInput>? DatabaseAccess = null);
public record AcceptInviteRequest(string Token, string Password);
public record ResetPasswordRequest(string? Token, string? Password);
