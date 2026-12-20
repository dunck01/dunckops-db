using System;
using System.Data.Common;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Common.Security;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.ControlPlane;

public record RevealDatabaseConnectionStringQuery(
    Guid CompanyId,
    Guid UserId,
    Guid DatabaseId,
    // Address of this server as the user reaches it (the panel's host): asks for the internet URL of a database with
    // internet access on. Null = the regular URL.
    string? PublicHost = null) : IRequest<RevealDatabaseConnectionStringDto?>;

public record RevealDatabaseConnectionStringDto(
    bool Usable,
    string? ConnectionString,
    string? Reason);

public class RevealDatabaseConnectionStringQueryHandler : IRequestHandler<RevealDatabaseConnectionStringQuery, RevealDatabaseConnectionStringDto?>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IEncryptionService _encryptionService;

    public RevealDatabaseConnectionStringQueryHandler(
        IApplicationDbContext context,
        IAuthorizationService authorizationService,
        IEncryptionService encryptionService)
    {
        _context = context;
        _authorizationService = authorizationService;
        _encryptionService = encryptionService;
    }

    public async Task<RevealDatabaseConnectionStringDto?> Handle(RevealDatabaseConnectionStringQuery request, CancellationToken cancellationToken)
    {
        var database = await _authorizationService.AssertDatabasePermissionAsync(
            request.CompanyId,
            request.UserId,
            request.DatabaseId,
            PermissionNames.Manage,
            cancellationToken);

        if (database is null)
        {
            return null;
        }

        var secret = database.ConnectionSecret;
        if (secret is null && database.ConnectionSecretId != Guid.Empty)
        {
            secret = await _context.Secrets
                .AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id == database.ConnectionSecretId && s.CompanyId == request.CompanyId, cancellationToken);
        }

        if (secret is null || string.IsNullOrWhiteSpace(secret.EncryptedValue))
        {
            return new RevealDatabaseConnectionStringDto(
                false,
                null,
                LocalizedText.Select(
                    "Este banco não possui credencial de conexão armazenada no cofre para gerar uma URL utilizável.",
                    "This database does not have a stored connection credential in the vault to build a usable URL."));
        }

        string decrypted;
        try
        {
            decrypted = _encryptionService.Decrypt(secret.EncryptedValue)?.Trim() ?? string.Empty;
        }
        catch
        {
            return new RevealDatabaseConnectionStringDto(
                false,
                null,
                LocalizedText.Select(
                    "Não foi possível descriptografar a credencial armazenada com segurança.",
                    "Unable to safely decrypt the stored connection credential."));
        }

        if (string.IsNullOrWhiteSpace(decrypted))
        {
            return new RevealDatabaseConnectionStringDto(
                false,
                null,
                LocalizedText.Select(
                    "A credencial armazenada para este banco está vazia.",
                    "The stored credential for this database is empty."));
        }

        var normalized = NormalizeExternalConnectionString(database, decrypted);
        if (!string.IsNullOrWhiteSpace(request.PublicHost) && !string.IsNullOrWhiteSpace(normalized))
        {
            var host = request.PublicHost.Trim().Trim('[', ']');
            if (!database.PublicAccessEnabled || database.PublicPort is not > 0 || Uri.CheckHostName(host) == UriHostNameType.Unknown)
                return new RevealDatabaseConnectionStringDto(false, null, LocalizedText.Select(
                    "O acesso pela internet não está ligado para este banco.", "Internet access is not on for this database."));
            normalized = ToPublicEndpoint(database, normalized, host.Contains(':') ? $"[{host}]" : host, database.PublicPort.Value);
        }
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return new RevealDatabaseConnectionStringDto(
                false,
                null,
                LocalizedText.Select(
                    "A credencial armazenada não contém usuário e senha completos para gerar uma URL utilizável.",
                    "The stored credential does not contain a complete username and password to build a usable URL."));
        }

        _context.AuditLogs.Add(new AuditLog
        {
            CompanyId = request.CompanyId,
            ProjectId = database.ProjectId,
            UserId = request.UserId,
            Action = "database.connection_string_accessed",
            EntityType = "DatabaseInstance",
            EntityId = database.Id,
            Metadata = JsonSerializer.Serialize(new
            {
                databaseId = database.Id,
                databaseName = database.Name,
                engine = database.Engine.ToString().ToLowerInvariant(),
                variant = string.IsNullOrWhiteSpace(request.PublicHost) ? "server" : "internet"
            })
        });
        await _context.SaveChangesAsync(cancellationToken);

        return new RevealDatabaseConnectionStringDto(true, normalized, null);
    }

    private static string? NormalizeExternalConnectionString(DatabaseInstance database, string rawConnectionString)
    {
        if (database.Engine != DatabaseEngine.Postgresql)
        {
            return NormalizeNativeEngineConnectionString(database, rawConnectionString);
        }

        // A port published only on this server's loopback is not reachable through the public address.
        var loopbackOnly = database.PublishedPort is > 0
            && System.Net.IPAddress.TryParse(database.PublishedBindAddress, out var publishedBind) && System.Net.IPAddress.IsLoopback(publishedBind);
        var externalHost = loopbackOnly ? "127.0.0.1" : !string.IsNullOrWhiteSpace(database.Host) ? database.Host.Trim() : "localhost";
        var externalPort = loopbackOnly ? database.PublishedPort!.Value : database.Port > 0 ? database.Port : 5432;
        var defaultDbName = !string.IsNullOrWhiteSpace(database.DatabaseName) ? database.DatabaseName.Trim() : "postgres";

        if (Uri.TryCreate(rawConnectionString, UriKind.Absolute, out var uri) &&
            (uri.Scheme.Equals("postgres", StringComparison.OrdinalIgnoreCase) ||
             uri.Scheme.Equals("postgresql", StringComparison.OrdinalIgnoreCase)))
        {
            var userInfo = uri.UserInfo.Split(':', 2);
            var username = userInfo.Length > 0 ? Uri.UnescapeDataString(userInfo[0]) : string.Empty;
            var password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : string.Empty;
            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
            {
                return null;
            }

            var uriHost = uri.Host;
            var useDatabaseEndpoint =
                loopbackOnly ||
                string.IsNullOrWhiteSpace(uriHost) ||
                uriHost.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                uriHost.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                uriHost.Equals("host.docker.internal", StringComparison.OrdinalIgnoreCase) ||
                uriHost.Equals("docker-agent", StringComparison.OrdinalIgnoreCase) ||
                uriHost.Equals(database.Name, StringComparison.OrdinalIgnoreCase) ||
                uriHost.Equals(database.ResolveContainerName(), StringComparison.OrdinalIgnoreCase);

            var finalHost = useDatabaseEndpoint ? externalHost : uriHost;
            var finalPort = useDatabaseEndpoint || uri.IsDefaultPort ? externalPort : uri.Port;
            var pathDb = uri.AbsolutePath.Trim('/');
            var finalDb = string.IsNullOrWhiteSpace(pathDb) ? defaultDbName : Uri.UnescapeDataString(pathDb);

            return $"postgresql://{Uri.EscapeDataString(username)}:{Uri.EscapeDataString(password)}@{finalHost}:{finalPort}/{Uri.EscapeDataString(finalDb)}";
        }

        try
        {
            var builder = new DbConnectionStringBuilder { ConnectionString = rawConnectionString };
            var username = TryGetConnectionValue(builder, "Username", "User ID", "UserId", "User", "Uid");
            var password = TryGetConnectionValue(builder, "Password", "Pwd");
            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
            {
                return null;
            }

            var builderHost = TryGetConnectionValue(builder, "Host", "Server", "Data Source") ?? string.Empty;
            var portStr = TryGetConnectionValue(builder, "Port");
            var parsedPort = int.TryParse(portStr, out var p) && p > 0 ? p : 0;
            var builderDatabase = TryGetConnectionValue(builder, "Database", "Initial Catalog");

            var useDatabaseEndpoint =
                loopbackOnly ||
                string.IsNullOrWhiteSpace(builderHost) ||
                builderHost.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                builderHost.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                builderHost.Equals("host.docker.internal", StringComparison.OrdinalIgnoreCase) ||
                builderHost.Equals("docker-agent", StringComparison.OrdinalIgnoreCase) ||
                builderHost.Equals(database.Name, StringComparison.OrdinalIgnoreCase) ||
                builderHost.Equals(database.ResolveContainerName(), StringComparison.OrdinalIgnoreCase);

            var finalHost = useDatabaseEndpoint ? externalHost : builderHost;
            var finalPort = useDatabaseEndpoint || parsedPort <= 0 ? externalPort : parsedPort;
            var finalDb = string.IsNullOrWhiteSpace(builderDatabase) ? defaultDbName : builderDatabase;

            return $"postgresql://{Uri.EscapeDataString(username)}:{Uri.EscapeDataString(password)}@{finalHost}:{finalPort}/{Uri.EscapeDataString(finalDb)}";
        }
        catch
        {
            return null;
        }
    }

    // Same credentials and database, at the internet proxy's address. A MongoDB replica set announces its members by
    // their internal Docker names, so an internet client connects directly to the node instead of discovering the set.
    private static string? ToPublicEndpoint(DatabaseInstance database, string connectionString, string host, int port)
    {
        if (Uri.TryCreate(connectionString, UriKind.Absolute, out var uri) && uri.Scheme is "postgresql" or "postgres" or "mysql" or "mariadb" or "mongodb")
        {
            var builder = new UriBuilder(uri) { Host = host, Port = port };
            if (database.Engine == DatabaseEngine.Mongodb)
            {
                var query = (builder.Query.TrimStart('?')).Split('&', StringSplitOptions.RemoveEmptyEntries)
                    .Where(p => !p.StartsWith("replicaSet=", StringComparison.OrdinalIgnoreCase) && !p.StartsWith("directConnection=", StringComparison.OrdinalIgnoreCase))
                    .Append("directConnection=true");
                builder.Query = string.Join('&', query);
            }
            return builder.Uri.GetComponents(UriComponents.AbsoluteUri, UriFormat.UriEscaped);
        }
        // Key=value form: swap only the host and port values, keeping the engine's own keys and order.
        var hostPattern = new System.Text.RegularExpressions.Regex(@"(^|;)(\s*(?:Host|Server|Data Source)\s*=)[^;]*", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!hostPattern.IsMatch(connectionString)) return null;
        var result = hostPattern.Replace(connectionString, m => $"{m.Groups[1].Value}{m.Groups[2].Value}{host}");
        var portText = port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var portPattern = new System.Text.RegularExpressions.Regex(@"(^|;)(\s*Port\s*=)[^;]*", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return portPattern.IsMatch(result)
            ? portPattern.Replace(result, m => $"{m.Groups[1].Value}{m.Groups[2].Value}{portText}")
            : $"{result.TrimEnd(';')};Port={portText};";
    }

    private static string? TryGetConnectionValue(DbConnectionStringBuilder builder, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (builder.TryGetValue(key, out var raw) && raw is not null)
            {
                var value = raw.ToString()?.Trim();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value;
                }
            }
        }

        return null;
    }

    private static string NormalizeNativeEngineConnectionString(DatabaseInstance database, string rawConnectionString)
    {
        if (database.PublishedPort is not > 0 || string.IsNullOrWhiteSpace(database.PublishedBindAddress))
        {
            return rawConnectionString;
        }

        var bind = database.PublishedBindAddress.Trim();
        var publishedHost = bind.Contains(':') && !bind.StartsWith('[') ? $"[{bind}]" : bind;
        var publishedPort = database.PublishedPort.Value;

        if (database.Engine == DatabaseEngine.Mongodb)
        {
            if (Uri.TryCreate(rawConnectionString, UriKind.Absolute, out var mongoUri) &&
                (mongoUri.Scheme.Equals("mongodb", StringComparison.OrdinalIgnoreCase) ||
                 mongoUri.Scheme.Equals("mongodb+srv", StringComparison.OrdinalIgnoreCase)))
            {
                var uriBuilder = new UriBuilder(mongoUri)
                {
                    Host = publishedHost,
                    Port = publishedPort
                };
                return uriBuilder.Uri.GetComponents(UriComponents.AbsoluteUri, UriFormat.UriEscaped);
            }
            return rawConnectionString;
        }

        if (database.Engine is DatabaseEngine.Mysql or DatabaseEngine.Mariadb)
        {
            if (Uri.TryCreate(rawConnectionString, UriKind.Absolute, out var mysqlUri) &&
                (mysqlUri.Scheme.Equals("mysql", StringComparison.OrdinalIgnoreCase) ||
                 mysqlUri.Scheme.Equals("mariadb", StringComparison.OrdinalIgnoreCase)))
            {
                var uriBuilder = new UriBuilder(mysqlUri)
                {
                    Host = publishedHost,
                    Port = publishedPort
                };
                return uriBuilder.Uri.GetComponents(UriComponents.AbsoluteUri, UriFormat.UriEscaped);
            }

            try
            {
                var builder = new DbConnectionStringBuilder { ConnectionString = rawConnectionString };
                if (builder.ContainsKey("Server")) builder["Server"] = publishedHost;
                else if (builder.ContainsKey("Host")) builder["Host"] = publishedHost;
                else builder["Server"] = publishedHost;
                builder["Port"] = publishedPort;
                return builder.ConnectionString;
            }
            catch
            {
                return rawConnectionString;
            }
        }

        if (database.Engine == DatabaseEngine.Cassandra)
        {
            var parts = rawConnectionString.Split(';', StringSplitOptions.RemoveEmptyEntries);
            var rebuilt = new System.Collections.Generic.List<string>(parts.Length + 2);
            var hasContactPoints = false;
            var hasPort = false;
            foreach (var rawPart in parts)
            {
                var idx = rawPart.IndexOf('=');
                if (idx <= 0)
                {
                    rebuilt.Add(rawPart);
                    continue;
                }
                var key = rawPart[..idx].Trim();
                if (key.Equals("Contact Points", StringComparison.OrdinalIgnoreCase) ||
                    key.Equals("ContactPoints", StringComparison.OrdinalIgnoreCase))
                {
                    rebuilt.Add($"Contact Points={publishedHost}");
                    hasContactPoints = true;
                }
                else if (key.Equals("Port", StringComparison.OrdinalIgnoreCase))
                {
                    rebuilt.Add($"Port={publishedPort}");
                    hasPort = true;
                }
                else
                {
                    rebuilt.Add(rawPart.Trim());
                }
            }
            if (!hasContactPoints) rebuilt.Insert(0, $"Contact Points={publishedHost}");
            if (!hasPort) rebuilt.Add($"Port={publishedPort}");
            return string.Join(";", rebuilt) + ";";
        }

        return rawConnectionString;
    }
}
