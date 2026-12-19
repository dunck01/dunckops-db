using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Commands.Auth;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Exceptions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;

namespace DunckOps.Api.Endpoints;

public class SetupEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/setup").WithTags("Setup");

        group.MapGet("/status", async (IApplicationDbContext context, IConfiguration configuration, HttpContext httpContext) =>
        {
            var hasCompany = await context.Companies.AsNoTracking().AnyAsync(httpContext.RequestAborted);
            return Results.Ok(new { installed = hasCompany, setupAvailable = !hasCompany && SetupAuthorization.IsAvailable(configuration), requiresSetupToken = SetupAuthorization.RequiresToken(configuration) });
        }).AllowAnonymous().RequireRateLimiting("sensitive");

        group.MapPost("/", async (SetupRequest request, MediatR.IMediator mediator, HttpContext httpContext) =>
        {
            var command = new BootstrapOwnerCommand(
                CompanyName: request.CompanyName ?? "",
                AdminName: request.AdminName,
                AdminEmail: request.AdminEmail,
                AdminPassword: request.AdminPassword,
                SetupToken: request.SetupToken
            );

            var result = await mediator.Send(command, httpContext.RequestAborted);

            SetAuthCookies(httpContext, result.AccessToken!, result.RefreshToken!, result.RefreshExpiresAt!.Value);

            return Results.Created("", new
            {
                success = true,
                user = result.User,
                company = result.Company,
                member = result.Member
            });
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
}

public record SetupRequest(string? CompanyName, string AdminName, string AdminEmail, string AdminPassword, string? SetupToken = null);
