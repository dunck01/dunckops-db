using Hangfire.Dashboard;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Security.Cryptography;
using System.Text;

namespace DunckOps.Api.Middlewares;

public class HangfireAuthorizationFilter : IDashboardAuthorizationFilter
{
    public bool Authorize(DashboardContext context)
    {
        var httpContext = context.GetHttpContext();

        var configuration = httpContext.RequestServices.GetRequiredService<IConfiguration>();
        var expectedUsername = configuration["HANGFIRE_USERNAME"];
        var expectedPassword = configuration["HANGFIRE_PASSWORD"];

        if (string.IsNullOrEmpty(expectedUsername) || string.IsNullOrEmpty(expectedPassword))
        {
            httpContext.Response.StatusCode = StatusCodes.Status403Forbidden;
            return false;
        }

        var authHeader = httpContext.Request.Headers["Authorization"].ToString();
        if (!string.IsNullOrEmpty(authHeader) && authHeader.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var parameter = authHeader.Substring("Basic ".Length).Trim();
                var payload = Encoding.UTF8.GetString(Convert.FromBase64String(parameter));
                var parts = payload.Split(':', 2);
                if (parts.Length == 2)
                {
                    var username = parts[0];
                    var password = parts[1];

                    if (CryptographicOperations.FixedTimeEquals(
                        Encoding.UTF8.GetBytes(username),
                        Encoding.UTF8.GetBytes(expectedUsername)) &&
                        CryptographicOperations.FixedTimeEquals(
                        Encoding.UTF8.GetBytes(password),
                        Encoding.UTF8.GetBytes(expectedPassword)))
                    {
                        return true;
                    }
                }
            }
            catch
            {
            }
        }

        httpContext.Response.Headers["WWW-Authenticate"] = "Basic realm=\"Hangfire Dashboard\"";
        httpContext.Response.StatusCode = StatusCodes.Status401Unauthorized;

        return false;
    }
}

