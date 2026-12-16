using System.Net;
using System.Net.Sockets;
using System.Security;

namespace DunckOps.Infrastructure.Services;

internal static class ServerSshDestinationPolicy
{
    // Private LAN/VPS addresses are intentional in self-hosted deployments. Reject local/metadata/multicast destinations.
    public static async Task<string> ResolveAsync(string host, CancellationToken ct)
    {
        var addresses = await Dns.GetHostAddressesAsync(host, ct);
        if (addresses.Length == 0) throw new SocketException((int)SocketError.HostNotFound);
        if (addresses.Any(IsForbidden)) throw new SecurityException("SSH destination refused by policy.");
        return addresses[0].ToString();
    }
    private static bool IsForbidden(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) ||
            address.IsIPv6LinkLocal || address.IsIPv6Multicast || address.Equals(IPAddress.Parse("fd00:ec2::254"))) return true;
        var b = address.GetAddressBytes();
        return b.Length == 4 && (b[0] == 0 || b[0] >= 224 || b[0] == 169 && b[1] == 254 || address.Equals(IPAddress.Parse("100.100.100.200")));
    }
}
