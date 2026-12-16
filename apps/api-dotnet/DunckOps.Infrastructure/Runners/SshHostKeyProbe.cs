using System.Net;
using System.Net.Sockets;
using DunckOps.Application.Interfaces;
using Microsoft.Extensions.Configuration;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace DunckOps.Infrastructure.Runners;

// Discovery is opt-in and restricted to explicitly configured destinations.
public sealed class SshHostKeyProbe(IConfiguration configuration) : ISshHostKeyProbe
{
    private static readonly SemaphoreSlim Slots = new(4, 4);

    public async Task<SshHostKeyProbeResult> ProbeAsync(string host, int port, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(host) || host.Length > 255 || host != host.Trim() ||
            host.Any(char.IsControl) || port is < 1 or > 65535)
            return new("server_probe.invalid_target");

        var allowed = (configuration["SSH_ONBOARDING_ALLOWED_HOSTS"] ?? string.Empty)
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (!allowed.Contains(host, StringComparer.OrdinalIgnoreCase))
            return new("server_probe.target_not_allowed");

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(10));
        var acquired = false;
        try
        {
            await Slots.WaitAsync(budget.Token);
            acquired = true;
            var addresses = IPAddress.TryParse(host, out var literal)
                ? [literal] : await Dns.GetHostAddressesAsync(host, budget.Token);
            if (addresses.Length == 0 || addresses.Any(IsUnsafeAddress))
                return new("server_probe.target_not_allowed");

            // Use the resolved address, not the hostname, to prevent DNS rebinding.
            var connection = new ConnectionInfo(addresses[0].ToString(), port, "fingerprint-probe",
                new PasswordAuthenticationMethod("fingerprint-probe", string.Empty)) { Timeout = TimeSpan.FromSeconds(10) };
            using var client = new SshClient(connection);
            string? fingerprint = null;
            client.HostKeyReceived += (_, key) =>
            {
                fingerprint = "SHA256:" + key.FingerPrintSHA256;
                key.CanTrust = false; // Stop before authentication; no credentials or commands are sent.
            };

            try { await client.ConnectAsync(budget.Token); }
            catch (SshException) when (fingerprint != null) { return new("server_probe.ok", fingerprint); }
            return new("server_probe.failed");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new("server_probe.timeout");
        }
        catch (SocketException exception)
        {
            return new(ClassifySocketError(exception.SocketErrorCode));
        }
        catch (SshOperationTimeoutException)
        {
            return new("server_probe.timeout");
        }
        catch (SshException exception)
        {
            for (Exception? inner = exception.InnerException; inner != null; inner = inner.InnerException)
            {
                if (inner is SocketException socket) return new(ClassifySocketError(socket.SocketErrorCode));
                if (inner is SshOperationTimeoutException) return new("server_probe.timeout");
            }
            return new("server_probe.failed");
        }
        finally
        {
            if (acquired) Slots.Release();
        }
    }

    private static string ClassifySocketError(SocketError error) => error switch
    {
        SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain => "server_probe.dns_failed",
        SocketError.ConnectionRefused => "server_probe.connection_refused",
        SocketError.TimedOut => "server_probe.timeout",
        SocketError.HostUnreachable or SocketError.NetworkUnreachable => "server_probe.network_unreachable",
        _ => "server_probe.network_failed"
    };

    private static bool IsUnsafeAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)) return true;
        var b = address.GetAddressBytes();
        return address.AddressFamily == AddressFamily.InterNetwork
            ? b[0] == 0 || b[0] == 127 || b[0] >= 224 || b[0] == 169 && b[1] == 254
            : address.IsIPv6LinkLocal || address.IsIPv6Multicast || address.IsIPv6SiteLocal;
    }
}
