using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace DunckOps.Api.Helpers;

internal static class ConnectionStringHelper
{
    internal static string ResolvePostgresConnectionString(IConfiguration configuration, IHostEnvironment environment)
    {
        var configured = configuration.GetConnectionString("DefaultConnection");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }

        var databaseUrl = configuration["DATABASE_URL"];
        if (!string.IsNullOrWhiteSpace(databaseUrl))
        {
            return ConvertPostgresUrlToConnectionString(databaseUrl);
        }

        if (environment.IsProduction())
        {
            throw new InvalidOperationException("ConnectionStrings__DefaultConnection or DATABASE_URL must be configured in Production.");
        }

        return "Host=localhost;Port=54329;Database=pitr;Username=pitr;Password=pitr-local";
    }

    internal static string ConvertPostgresUrlToConnectionString(string value)
    {
        if (!value.StartsWith("postgres://", System.StringComparison.OrdinalIgnoreCase) &&
            !value.StartsWith("postgresql://", System.StringComparison.OrdinalIgnoreCase))
        {
            return value;
        }

        var uri = new System.Uri(value);
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(uri.Query);
        var parts = new System.Collections.Generic.List<string>
        {
            $"Host={uri.Host}",
            $"Port={(uri.IsDefaultPort ? 5432 : uri.Port)}",
            $"Database={System.Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'))}",
            $"Username={System.Uri.UnescapeDataString(uri.UserInfo.Split(':')[0])}"
        };

        var password = uri.UserInfo.Contains(':') ? uri.UserInfo.Split(':', 2)[1] : "";
        parts.Add($"Password={System.Uri.UnescapeDataString(password)}");

        if (query.TryGetValue("sslmode", out var sslMode))
        {
            parts.Add($"Ssl Mode={sslMode}");
        }

        return string.Join(';', parts) + ';';
    }
}
