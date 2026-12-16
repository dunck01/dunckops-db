using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using DunckOps.Application.Commands.ControlPlane;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Models;
using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace DunckOps.Infrastructure.Adapters;

public sealed class MySqlConnectionDiagnostic(IEncryptionService encryption, ILogger<MySqlConnectionDiagnostic> logger) : IMySqlConnectionDiagnostic
{
    public static EngineCapabilities Capabilities() => new()
    {
        Notes = ["Authenticated connection diagnostic only; backup operations use the separate engine-operations module."]
    };

    public async Task<bool> TestInstanceAsync(DatabaseInstance instance, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (instance.Engine is not (DatabaseEngine.Mysql or DatabaseEngine.Mariadb)
                || instance.ConnectionSecret == null) return false;
            var raw = encryption.Decrypt(instance.ConnectionSecret.EncryptedValue);
            await using var connection = new MySqlConnection(QueryConnectionStrings.MySql(instance, raw));
            await connection.OpenAsync(cancellationToken);
            await using var command = new MySqlCommand("SELECT 1", connection) { CommandTimeout = 3 };
            var result = await command.ExecuteScalarAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return Convert.ToInt32(result) == 1;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) when (cancellationToken.IsCancellationRequested) { cancellationToken.ThrowIfCancellationRequested(); throw; }
        catch (Exception error)
        {
            logger.LogWarning("Database connection check failed safely: engine={Engine}, provider={Provider}, host={Host}, port={Port}, exception={ExceptionType}, innerException={InnerExceptionType}, mysqlCode={MySqlCode}",
                instance.Engine, instance.Provider, instance.Host, instance.Port, error.GetType().Name, error.InnerException?.GetType().Name, (error as MySqlException)?.Number);
            return false;
        }
    }

    public async Task<MySqlConnectionDiagnosticResult> TestAsync(MySqlConnectionParameters parameters, CancellationToken cancellationToken)
    {
        MySqlConnectionDiagnosticResult Failure(string code, string message) =>
            new(false, code, message, parameters.Engine, Capabilities());

        cancellationToken.ThrowIfCancellationRequested();
        if (!(await new MySqlConnectionParametersValidator().ValidateAsync(parameters, cancellationToken)).IsValid)
            return Failure("connection.invalid_input", DunckOps.Application.Common.Helpers.LocalizedText.Select("Parâmetros de conexão inválidos.", "Invalid connection parameters."));

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var addresses = IPAddress.TryParse(parameters.Host, out var literal)
                ? [literal] : await Dns.GetHostAddressesAsync(parameters.Host, budget.Token);
            if (addresses.Length == 0 || addresses.Any(IsBlocked))
                return Failure("connection.host_blocked", DunckOps.Application.Common.Helpers.LocalizedText.Select("Destino de conexão não permitido.", "Connection destination not allowed."));

            // Pin one checked address: no DNS rebinding, failover, or server-directed redirects.
            var builder = new MySqlConnectionStringBuilder
            {
                Server = addresses[0].ToString(), Port = (uint)parameters.Port,
                Database = parameters.DatabaseName, UserID = parameters.Username, Password = parameters.Password,
                SslMode = parameters.TlsMode == "disabled" ? MySqlSslMode.Disabled : MySqlSslMode.Required,
                Pooling = false, AutoEnlist = false, ConnectionTimeout = 11, DefaultCommandTimeout = 3,
                CancellationTimeout = -1, ServerRedirectionMode = MySqlServerRedirectionMode.Disabled,
                AllowPublicKeyRetrieval = false, AllowLoadLocalInfile = false, PersistSecurityInfo = false
            };
            var sourceBuilder = new MySqlDataSourceBuilder(builder.ConnectionString);
            sourceBuilder.ConfigureTracing(options => options.WithSemanticConventionsKinds(MySqlConnectorSemanticConventionsKinds.Stable));
            if (parameters.TlsMode == "verify-full")
            {
                // Driver connects to pinned IP; validate certificate against original hostname instead.
                sourceBuilder.UseRemoteCertificateValidationCallback((_, certificate, presentedChain, errors) =>
                {
                    if (budget.IsCancellationRequested || certificate is not X509Certificate2 cert
                        || (errors & ~SslPolicyErrors.RemoteCertificateNameMismatch) != SslPolicyErrors.None
                        || !cert.MatchesHostname(parameters.Host)) return false;

                    // SslStream may already have fetched AIA while building the presented chain.
                    // Required does not check revocation. Fail closed using cached status only:
                    // online CRL/OCSP retrieval introduces certificate-controlled destinations and blocking I/O.
                    using var chain = new X509Chain();
                    chain.ChainPolicy.RevocationMode = X509RevocationMode.Offline;
                    chain.ChainPolicy.RevocationFlag = X509RevocationFlag.ExcludeRoot;
                    chain.ChainPolicy.DisableCertificateDownloads = true;
                    chain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;
                    chain.ChainPolicy.ApplicationPolicy.Add(new System.Security.Cryptography.Oid("1.3.6.1.5.5.7.3.1"));
                    if (presentedChain != null)
                        foreach (var element in presentedChain.ChainElements)
                            chain.ChainPolicy.ExtraStore.Add(element.Certificate);
                    return chain.Build(cert) && !budget.IsCancellationRequested;
                });
            }
            else if (parameters.TlsMode == "required")
            {
                // Explicit encrypted-only mode, never a fallback from verify-full.
                sourceBuilder.UseRemoteCertificateValidationCallback((_, _, _, _) => true);
            }
            // Data source defaults to null logging, independent of global driver logging configuration.
            await using var source = sourceBuilder.Build();
            await using var connection = source.CreateConnection();
            await connection.OpenAsync(budget.Token);
            await using var command = new MySqlCommand("SELECT 1", connection) { CommandTimeout = 3 };
            var result = await command.ExecuteScalarAsync(budget.Token);
            cancellationToken.ThrowIfCancellationRequested();
            if (budget.IsCancellationRequested) return Failure("connection.timeout", DunckOps.Application.Common.Helpers.LocalizedText.Select("Tempo de conexão excedido.", "Connection timed out."));
            return Convert.ToInt32(result) == 1
                ? new(true, null, DunckOps.Application.Common.Helpers.LocalizedText.Select("Conexão autenticada com sucesso.", "Connection authenticated successfully."), parameters.Engine, Capabilities())
                : Failure("connection.failed", DunckOps.Application.Common.Helpers.LocalizedText.Select("Não foi possível validar a conexão.", "Unable to validate the connection."));
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
        catch (Exception) when (budget.IsCancellationRequested)
        { return Failure("connection.timeout", DunckOps.Application.Common.Helpers.LocalizedText.Select("Tempo de conexão excedido.", "Connection timed out.")); }
        catch (MySqlException ex) when (ex.Number is 1044 or 1045 or 1698)
        { return Failure("connection.authentication_failed", "Autenticacao ou acesso ao banco recusado."); }
        catch (MySqlException ex) when (ex.Number == 1049)
        { return Failure("connection.database_not_found", DunckOps.Application.Common.Helpers.LocalizedText.Select("Banco de dados não encontrado.", "Database not found.")); }
        catch (MySqlException ex) when (ex.ErrorCode == MySqlErrorCode.CommandTimeoutExpired)
        { return Failure("connection.timeout", DunckOps.Application.Common.Helpers.LocalizedText.Select("Tempo de conexão excedido.", "Connection timed out.")); }
        catch (MySqlException ex) when (ex.InnerException is AuthenticationException)
        { return Failure("connection.tls_failed", DunckOps.Application.Common.Helpers.LocalizedText.Select("Não foi possível validar TLS.", "Unable to validate TLS.")); }
        catch (AuthenticationException)
        { return Failure("connection.tls_failed", DunckOps.Application.Common.Helpers.LocalizedText.Select("Não foi possível validar TLS.", "Unable to validate TLS.")); }
        catch (MySqlException ex)
        {
            logger.LogWarning("Transient MySQL connection check failed safely: mysqlCode={MySqlCode}, sqlState={SqlState}, tlsMode={TlsMode}",
                ex.Number, ex.SqlState, parameters.TlsMode);
            return Failure("connection.failed", DunckOps.Application.Common.Helpers.LocalizedText.Select("Não foi possível validar a conexão.", "Unable to validate the connection."));
        }
        catch (SocketException)
        { return Failure("connection.unreachable", DunckOps.Application.Common.Helpers.LocalizedText.Select("Destino de conexão indisponível.", "Connection destination unavailable.")); }
        catch (Exception)
        { return Failure("connection.failed", DunckOps.Application.Common.Helpers.LocalizedText.Select("Não foi possível validar a conexão.", "Unable to validate the connection.")); }
    }

    private static bool IsBlocked(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
            return bytes[0] == 0 || bytes[0] >= 224 || (bytes[0] == 169 && bytes[1] == 254)
                || address.Equals(IPAddress.Parse("100.100.100.200"));
        if (address.AddressFamily != AddressFamily.InterNetworkV6) return true;
        // Reject IPv6 link-local, multicast, unspecified, and transition mechanisms embedding IPv4.
        return address.Equals(IPAddress.IPv6Any) || address.IsIPv6LinkLocal || address.IsIPv6Multicast
            || address.Equals(IPAddress.Parse("fd00:ec2::254"))
            || (bytes[0] == 0 && bytes[1] == 0x64 && bytes[2] == 0xff && bytes[3] == 0x9b)
            || address.IsIPv6SiteLocal || (bytes[0] == 0x20 && bytes[1] == 0x02)
            || (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0 && bytes[3] == 0)
            || (bytes[0] == 0 && !address.Equals(IPAddress.IPv6Loopback));
    }
}
