using Microsoft.AspNetCore.Http;

namespace DunckOps.Api.Helpers;

internal static class SecurityHelper
{
    internal static bool RequiresCsrfValidation(HttpRequest request)
    {
        if (HttpMethods.IsGet(request.Method) ||
            HttpMethods.IsHead(request.Method) ||
            HttpMethods.IsOptions(request.Method) ||
            HttpMethods.IsTrace(request.Method))
        {
            return false;
        }

        // API tokens are sent explicitly in a header, never by the browser: no cookie, so no CSRF.
        if (DunckOps.Api.Services.ApiKeyAuthenticationHandler.IsApiKeyRequest(request))
        {
            return false;
        }

        var path = (request.Path.Value ?? string.Empty).TrimEnd('/');
        if (path.StartsWith("/hubs/", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (path.Equals("/internal/monitoring-events", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !path.Equals("/api/v1/auth/register", StringComparison.OrdinalIgnoreCase) &&
               !path.Equals("/api/v1/auth/login", StringComparison.OrdinalIgnoreCase) &&
               !path.Equals("/api/v1/auth/refresh", StringComparison.OrdinalIgnoreCase) &&
               !path.Equals("/api/v1/auth/sso/callback", StringComparison.OrdinalIgnoreCase) &&
               !path.Equals("/api/v1/auth/mfa/setup", StringComparison.OrdinalIgnoreCase) &&
               !path.Equals("/api/v1/auth/mfa/verify", StringComparison.OrdinalIgnoreCase) &&
               !path.Equals("/api/v1/auth/accept-invite", StringComparison.OrdinalIgnoreCase) &&
               !path.Equals("/api/v1/auth/reset-password", StringComparison.OrdinalIgnoreCase) &&
               !path.Equals("/api/v1/setup", StringComparison.OrdinalIgnoreCase) &&
               !path.Equals("/api/v1/setup/offline-request", StringComparison.OrdinalIgnoreCase);
    }
}
