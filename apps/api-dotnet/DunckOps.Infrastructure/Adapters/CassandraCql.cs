using System.Text.RegularExpressions;
using Cassandra;
using DunckOps.Application.Common.Helpers;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;

namespace DunckOps.Infrastructure.Adapters;

// Native DataStax C# driver connection string:
// Contact Points=<host>;Port=<port>;Username=<user>;Password=<password>;Default Keyspace=<keyspace>;
internal static class CassandraCql
{
    public const int DefaultPort = 9042;
    private static readonly Regex KeyspacePattern = new(@"\A[a-zA-Z][a-zA-Z0-9_]{0,47}\z", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> SystemKeyspaces = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "system_schema", "system_auth", "system_distributed", "system_traces", "system_views", "system_virtual_schema"
    };

    public static bool IsValidKeyspace(string? keyspace) =>
        keyspace is not null && KeyspacePattern.IsMatch(keyspace) && !SystemKeyspaces.Contains(keyspace);

    public static string QuoteIdentifier(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";

    public static string ConnectionString(DatabaseInstance database, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Credenciais de conexão Cassandra não configuradas.", "Cassandra connection credentials not configured."));
        var builder = new CassandraConnectionStringBuilder(raw);
        if (builder.ContactPoints is not { Length: > 0 } || builder.ContactPoints.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Contact Points obrigatório.", "Contact Points required."));
        if (string.IsNullOrWhiteSpace(builder.Username) || string.IsNullOrEmpty(builder.Password))
            throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Username e Password obrigatórios: o perfil exige PasswordAuthenticator.", "Username and Password required: the profile requires PasswordAuthenticator."));
        if (!IsValidKeyspace(database.DatabaseName)) throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Keyspace autorizado inválido ou de sistema.", "Authorized keyspace invalid or a system keyspace."));
        builder.DefaultKeyspace = database.DatabaseName;
        if (builder.Port <= 0) builder.Port = database.Port > 0 ? database.Port : DefaultPort;
        if (ProvisionedDatabaseEndpoint.RegisteredInternal(database) is { } endpoint)
        {
            builder.ContactPoints = [endpoint.Host];
            builder.Port = endpoint.Port;
        }
        else if (ProvisionedDatabaseEndpoint.RunningInContainer
                 && database.Provider is DatabaseProvider.Docker or DatabaseProvider.DockerClone
                 && builder.ContactPoints.All(host => host is "localhost" or "127.0.0.1"))
        {
            builder.ContactPoints = [database.ResolveContainerName()];
        }
        return builder.ConnectionString;
    }

    public sealed class Connection(ICluster cluster, ISession session) : IAsyncDisposable
    {
        public ISession Session { get; } = session;

        public async Task<RowSet> ExecuteAsync(IStatement statement, CancellationToken cancellationToken)
            => await Session.ExecuteAsync(statement).WaitAsync(cancellationToken);

        public async ValueTask DisposeAsync()
        {
            try { await Session.ShutdownAsync(); } catch { /* Best effort. */ }
            try { await cluster.ShutdownAsync(); } catch { /* Best effort. */ }
        }
    }

    public static async Task<Connection> ConnectAsync(DatabaseInstance database, string? raw, CancellationToken cancellationToken)
    {
        DunckOps.Application.Common.Helpers.ProvisionedDatabaseEndpoint.RejectRemoteDirectConnection(database);
        return await ConnectAsync(ConnectionString(database, raw), database.DatabaseName, cancellationToken);
    }

    public static async Task<Connection> ConnectAsync(string connectionString, string? keyspace, CancellationToken cancellationToken)
    {
        var cluster = Cluster.Builder()
            .WithConnectionString(connectionString)
            .WithSocketOptions(new SocketOptions().SetConnectTimeoutMillis(5000).SetReadTimeoutMillis(15000))
            .WithQueryOptions(new QueryOptions().SetConsistencyLevel(ConsistencyLevel.LocalOne).SetPageSize(500))
            .WithReconnectionPolicy(new ConstantReconnectionPolicy(2000))
            .WithMaxSchemaAgreementWaitSeconds(5)
            .Build();
        try
        {
            var session = string.IsNullOrWhiteSpace(keyspace)
                ? await cluster.ConnectAsync().WaitAsync(cancellationToken)
                : await cluster.ConnectAsync(keyspace).WaitAsync(cancellationToken);
            return new Connection(cluster, session);
        }
        catch
        {
            try { await cluster.ShutdownAsync(); } catch { /* Best effort. */ }
            throw;
        }
    }

    public static bool IsAuthenticationFailure(Exception exception)
    {
        for (Exception? current = exception; current != null; current = current.InnerException)
        {
            if (current is AuthenticationException) return true;
            if (current is NoHostAvailableException noHost && noHost.Errors.Values.Any(IsAuthenticationFailure)) return true;
        }
        return false;
    }
}
