using System.Net;
using System.Net.Sockets;

// Proxy mode of the agent image (`dotnet DunckOps.DockerAgent.dll tcp-proxy`): publishes one managed database on the
// internet without recreating or restarting it. It runs in its own container, attached to the database's Docker network,
// and forwards raw TCP (the engine's own protocol and TLS stay end to end). Optional source allowlist (IPs or CIDRs).
public static class TcpProxy
{
    public const int ListenPort = 15000;

    public static async Task<int> RunAsync()
    {
        var targetHost = Environment.GetEnvironmentVariable("PROXY_TARGET_HOST");
        if (string.IsNullOrWhiteSpace(targetHost) || !int.TryParse(Environment.GetEnvironmentVariable("PROXY_TARGET_PORT"), out var targetPort)
            || targetPort is < 1 or > 65535)
        {
            Console.Error.WriteLine("tcp-proxy: PROXY_TARGET_HOST and PROXY_TARGET_PORT are required.");
            return 2;
        }
        if (!TryParseAllowlist(Environment.GetEnvironmentVariable("PROXY_ALLOW"), out var allow))
        {
            Console.Error.WriteLine("tcp-proxy: PROXY_ALLOW has an invalid IP or CIDR.");
            return 2;
        }

        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => stop.Cancel();

        var listener = new TcpListener(IPAddress.IPv6Any, ListenPort);
        listener.Server.DualMode = true;
        listener.Start(512);
        Console.WriteLine($"tcp-proxy: listening on {ListenPort} -> {targetHost}:{targetPort}; allow={(allow.Count == 0 ? "any" : string.Join(',', allow))}");
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(stop.Token);
                _ = HandleAsync(client, targetHost, targetPort, allow, stop.Token);
            }
        }
        catch (OperationCanceledException) { }
        finally { listener.Stop(); }
        return 0;
    }

    public static bool TryParseAllowlist(string? raw, out List<IPNetwork> networks)
    {
        networks = new List<IPNetwork>();
        foreach (var item in (raw ?? "").Split([',', ' ', '\n', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (IPNetwork.TryParse(item, out var network)) networks.Add(network);
            else if (IPAddress.TryParse(item, out var address))
                networks.Add(new IPNetwork(address, address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128));
            else return false;
        }
        return true;
    }

    static bool Allowed(IPAddress remote, List<IPNetwork> allow)
    {
        if (allow.Count == 0) return true;
        if (remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();
        return allow.Any(n => n.Contains(remote));
    }

    static async Task HandleAsync(TcpClient client, string targetHost, int targetPort, List<IPNetwork> allow, CancellationToken ct)
    {
        using (client)
        {
            var remote = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
            if (remote is null || !Allowed(remote, allow))
            {
                Console.WriteLine($"tcp-proxy: refused {(remote?.IsIPv4MappedToIPv6 == true ? remote.MapToIPv4() : remote)} (not in the allowed list)");
                return;
            }
            try
            {
                using var upstream = new TcpClient { NoDelay = true };
                using (var connect = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    connect.CancelAfter(TimeSpan.FromSeconds(10));
                    await upstream.ConnectAsync(targetHost, targetPort, connect.Token);
                }
                client.NoDelay = true;
                client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                upstream.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                await using var downStream = client.GetStream();
                await using var upStream = upstream.GetStream();
                var toUpstream = PumpAsync(downStream, upstream.Client, upStream, ct);
                var toClient = PumpAsync(upStream, client.Client, downStream, ct);
                // One side finished: give the other a moment to drain its half-closed direction, then drop both.
                await Task.WhenAny(toUpstream, toClient);
                await Task.WhenAny(Task.WhenAll(toUpstream, toClient), Task.Delay(TimeSpan.FromSeconds(30), ct));
            }
            catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException)
            {
                // Connection closed or target unavailable; the client sees the drop like a direct connection would.
            }
        }
    }

    // Copies one direction; at end of stream half-closes the other side so protocol shutdowns pass through.
    static async Task PumpAsync(Stream from, Socket toSocket, Stream to, CancellationToken ct)
    {
        try
        {
            await from.CopyToAsync(to, 81920, ct);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { }
        finally
        {
            try { toSocket.Shutdown(SocketShutdown.Send); } catch (Exception) { }
        }
    }
}
