using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Application.Common.Helpers;
using MongoDB.Driver;
using MongoDB.Driver.Core.Configuration;
using MySqlConnector;

namespace DunckOps.Infrastructure.Adapters;

internal static class QueryConnectionStrings
{
    public static string MySql(DatabaseInstance database, string? raw)
    {
        ProvisionedDatabaseEndpoint.RejectRemoteDirectConnection(database);
        if (string.IsNullOrWhiteSpace(raw)) throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Credenciais de conexão não configuradas.", "Connection credentials not configured."));
        MySqlConnectionStringBuilder builder;
        if (raw.StartsWith("mysql://", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("mariadb://", StringComparison.OrdinalIgnoreCase))
        {
            var uri = new Uri(raw);
            if (uri.Fragment.Length != 0 || uri.AbsolutePath.Trim('/').Contains('/')) throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("URI de conexão inválida.", "Invalid connection URI."));
            var user = uri.UserInfo.Split(':', 2);
            if (user.Length != 2) throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Credenciais de conexão não configuradas.", "Connection credentials not configured."));
            builder = new MySqlConnectionStringBuilder
            {
                Server = uri.Host, Port = uri.Port > 0 ? (uint)uri.Port : 3306,
                Database = Uri.UnescapeDataString(uri.AbsolutePath.Trim('/')),
                UserID = Uri.UnescapeDataString(user[0]), Password = Uri.UnescapeDataString(user[1]),
                SslMode = MySqlSslMode.VerifyFull
            };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = pair.Split('=', 2);
                var key = Uri.UnescapeDataString(parts[0]);
                if (parts.Length != 2 || !seen.Add("tls") ||
                    !(key.Equals("tlsMode", StringComparison.OrdinalIgnoreCase) || key.Equals("sslMode", StringComparison.OrdinalIgnoreCase) || key.Equals("ssl-mode", StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Opção de conexão URI não suportada; use formato nativo para certificados.", "URI connection option not supported; use the native format for certificates."));
                builder.SslMode = Uri.UnescapeDataString(parts[1]).ToLowerInvariant() switch
                {
                    "verify-full" or "verifyfull" => MySqlSslMode.VerifyFull, "verify-ca" or "verifyca" => MySqlSslMode.VerifyCA,
                    "required" => MySqlSslMode.Required, "disabled" => MySqlSslMode.Disabled,
                    _ => throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Modo TLS inválido.", "Invalid TLS mode."))
                };
            }
        }
        else
        {
            builder = new MySqlConnectionStringBuilder(raw);
            var isDocker = database.Provider is DatabaseProvider.Docker or DatabaseProvider.DockerClone;
            if (!builder.ContainsKey("SSL Mode") && !builder.ContainsKey("SslMode") && !builder.ContainsKey("sslmode"))
            {
                builder.SslMode = isDocker ? MySqlSslMode.Disabled : MySqlSslMode.VerifyFull;
            }
            if (builder.SslMode == MySqlSslMode.Preferred)
            {
                if (isDocker)
                    builder.SslMode = MySqlSslMode.Disabled;
                else
                    throw new ArgumentException("TLS Preferred permite downgrade; configure Required ou VerifyFull.");
            }
        }
        if (string.IsNullOrWhiteSpace(database.DatabaseName) || string.IsNullOrWhiteSpace(builder.UserID))
            throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Banco autorizado ou usuário não configurados.", "Authorized database or user not configured."));
        builder.Database = database.DatabaseName;
        if (ProvisionedDatabaseEndpoint.RegisteredInternal(database) is { } endpoint)
        {
            builder.Server = endpoint.Host;
            builder.Port = (uint)endpoint.Port;
        }
        else if (ProvisionedDatabaseEndpoint.RunningInContainer &&
                 (database.Provider is DatabaseProvider.Docker or DatabaseProvider.DockerClone) &&
                 (string.IsNullOrWhiteSpace(builder.Server) || builder.Server == "localhost" || builder.Server == "127.0.0.1"))
        {
            builder.Server = database.ResolveContainerName();
        }
        // Managed containers talk plaintext on the internal Docker network: after a MySQL restart, caching_sha2_password needs the
        // server RSA key for the first full authentication. Never enabled for TLS or external hosts.
        if (database.Provider is DatabaseProvider.Docker or DatabaseProvider.DockerClone && builder.SslMode == MySqlSslMode.Disabled)
            builder.AllowPublicKeyRetrieval = true;
        builder.AllowLoadLocalInfile = false;
        builder.AllowUserVariables = false;
        builder.PersistSecurityInfo = false;
        builder.ConnectionTimeout = 10;
        builder.DefaultCommandTimeout = 30;
        return builder.ConnectionString;
    }

    public static string Mongo(DatabaseInstance database, string? raw, CancellationToken cancellationToken = default)
    {
        ProvisionedDatabaseEndpoint.RejectRemoteDirectConnection(database);
        if (string.IsNullOrWhiteSpace(raw) || !(raw.StartsWith("mongodb://", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("mongodb+srv://", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("URI e credenciais MongoDB não configuradas.", "MongoDB URI and credentials not configured."));
        var builder = new MongoUrlBuilder(raw);
        if (string.IsNullOrWhiteSpace(database.DatabaseName)) throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Banco autorizado não configurado.", "Authorized database not configured."));
        var original = builder.ToMongoUrl();
        if (original.Scheme == ConnectionStringScheme.MongoDBPlusSrv && original.AuthenticationSource == null)
        {
            // TXT can supply authSource; do not replace it with the rewritten database path.
            using var resolution = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            resolution.CancelAfter(TimeSpan.FromSeconds(10));
            original = original.Resolve(resolveHosts: false, resolution.Token);
        }
        var credential = MongoClientSettings.FromUrl(original).Credential;
        if (credential != null) builder.AuthenticationSource = credential.Source;
        builder.DatabaseName = database.DatabaseName;
        if (ProvisionedDatabaseEndpoint.RegisteredInternal(database) is { } endpoint)
        {
            if (original.Scheme != ConnectionStringScheme.MongoDB)
                throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Docker registrado exige endpoint Mongo direto, não SRV.", "Registered Docker requires a direct Mongo endpoint, not SRV."));
            builder.Server = new MongoServerAddress(endpoint.Host, endpoint.Port);
        }
        return builder.ToMongoUrl().ToString();
    }
}
