using System.Net;
using System.Net.Sockets;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Interfaces.Adapters;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Models;
using MongoDB.Driver;
using MySqlConnector;
using Npgsql;

namespace DunckOps.Infrastructure.Adapters;

// Existing request/route retained for compatibility; supports all native engines.
public sealed class EngineConnectionDiagnostic(IEncryptionService encryption, IEngineAdapterRegistry registry) : IMySqlConnectionDiagnostic
{
    public async Task<MySqlConnectionDiagnosticResult> TestAsync(MySqlConnectionParameters p, CancellationToken cancellationToken)
    {
        MySqlConnectionDiagnosticResult Failure(string code) => new(false, code,
            LocalizedText.Select("Não foi possível validar a conexão. Verifique destino, credenciais e TLS.", "Unable to validate the connection. Check destination, credentials and TLS."), p.Engine,
            new EngineCapabilities { Notes = [LocalizedText.Select("PITR não confirmado.", "PITR not confirmed.")] });
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            var engine = Enum.Parse<DatabaseEngine>(p.Engine, true);
            // Only customer infrastructure. Pin checked IP: no DNS rebinding/SRV redirects.
            var addresses = IPAddress.TryParse(p.Host, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(p.Host, budget.Token);
            if (addresses.Length == 0 || addresses.Any(a => !IsPrivate(a))) return Failure("connection.host_blocked");
            var host = addresses[0].ToString();
            var raw = engine switch
            {
                DatabaseEngine.Postgresql => new NpgsqlConnectionStringBuilder { Host = host, Port = p.Port, Database = p.DatabaseName,
                    Username = p.Username, Password = p.Password, SslMode = p.TlsMode == "disabled" ? SslMode.Disable : SslMode.Require, Pooling = false }.ConnectionString,
                DatabaseEngine.Mysql or DatabaseEngine.Mariadb => new MySqlConnectionStringBuilder { Server = host, Port = (uint)p.Port, Database = p.DatabaseName,
                    UserID = p.Username, Password = p.Password, SslMode = p.TlsMode == "disabled" ? MySqlSslMode.Disabled : MySqlSslMode.Required,
                    ServerRedirectionMode = MySqlServerRedirectionMode.Disabled, Pooling = false }.ConnectionString,
                DatabaseEngine.Mongodb => new MongoUrlBuilder { Server = new MongoServerAddress(host, p.Port), DatabaseName = p.DatabaseName,
                    Username = string.IsNullOrEmpty(p.Username) ? null : p.Username, Password = string.IsNullOrEmpty(p.Username) ? null : p.Password,
                    AuthenticationSource = string.IsNullOrEmpty(p.Username) ? null : p.AuthenticationSource ?? p.DatabaseName, DirectConnection = true, UseTls = p.TlsMode != "disabled", AllowInsecureTls = p.TlsMode == "required" }.ToString(),
                DatabaseEngine.Cassandra => new Cassandra.CassandraConnectionStringBuilder { ContactPoints = [host], Port = p.Port,
                    Username = p.Username, Password = p.Password, DefaultKeyspace = p.DatabaseName }.ConnectionString,
                _ => throw new NotSupportedException()
            };
            var instance = DatabaseInstance.Create(Guid.Empty, Guid.Empty, "preflight", DatabaseProvider.External, null, null,
                Guid.Empty, engine, host, p.Port, p.DatabaseName);
            instance.ConnectionSecret = new Secret { Name = "preflight", EncryptedValue = encryption.Encrypt(raw) };
            var result = await registry.GetPreflight(engine).RunAsync(instance, budget.Token,
                p.TlsMode == "verify-full" ? p.Host : null);
            var capabilities = EngineCapabilities.FromPreflight(engine, result);
            return new(result.Success, result.ErrorCode, result.Message, p.Engine, capabilities, result);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested) { cancellationToken.ThrowIfCancellationRequested(); throw; }
        catch (OperationCanceledException) { return Failure("connection.timeout"); }
        catch { return Failure("connection.failed"); }
    }

    private static bool IsPrivate(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        var b = address.GetAddressBytes();
        return address.AddressFamily == AddressFamily.InterNetwork
            ? b[0] == 10 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168
            : address.AddressFamily == AddressFamily.InterNetworkV6 && (b[0] & 0xfe) == 0xfc;
    }
}
