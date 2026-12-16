using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DunckOps.Application.Interfaces;
using Renci.SshNet;

namespace DunckOps.Infrastructure.Services;

public sealed partial class ServerAgentOperationsTransport
{
    public async Task<string> MaintenanceGateAsync(ServerSshAccess service, string agentKey, Guid companyId, Guid serverId, Guid bindingId,
        Guid agentId, Guid attemptId, Guid operationId, long revision, string action, CancellationToken ct)
    {
        if (action is not ("acquire" or "inspect" or "release" or "floor" or "advance" or "inspect_epoch" or "initialize") || service.User != "db-pitr-agent" || revision < 1) return "unknown";
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            using var lease = await ServerSshConcurrency.AcquireAsync(service.Host, deadline.Token);
            using var data = new MemoryStream(Encoding.UTF8.GetBytes(service.PrivateKey!));
            using var key = new PrivateKeyFile(data);
            using var ssh = new SshClient(new ConnectionInfo(await ServerSshDestinationPolicy.ResolveAsync(service.Host, deadline.Token), service.Port,
                service.User, new PrivateKeyAuthenticationMethod(service.User, key)) { Timeout = TimeSpan.FromSeconds(15) });
            ssh.HostKeyReceived += (_, e) => e.CanTrust = "SHA256:" + e.FingerPrintSHA256 == service.Fingerprint;
            await ssh.ConnectAsync(deadline.Token);
            using var tunnel = new ForwardedPortLocal("127.0.0.1", 0, "127.0.0.1", 8080); ssh.AddForwardedPort(tunnel); tunnel.Start();
            using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false };
            using var http = new HttpClient(handler) { BaseAddress = new Uri($"http://127.0.0.1:{tunnel.BoundPort}/"), Timeout = Timeout.InfiniteTimeSpan };
            http.DefaultRequestHeaders.Add("X-Agent-Key", agentKey);
            var challenge = AgentIdentityChallengeVerifier.Create(companyId, serverId, bindingId, attemptId);
            using var identityResponse = await http.PostAsJsonAsync("api/agent-identity/challenge", challenge, deadline.Token);
            if (!identityResponse.IsSuccessStatusCode || !AgentIdentityChallengeVerifier.Matches(await Bounded(identityResponse, deadline.Token), challenge, agentId)) return "unknown";
            using var response = await http.PostAsJsonAsync("api/agent-maintenance/" + (action == "floor" ? "inspect" : action), new { operationId, revision }, deadline.Token);
            if (response.StatusCode == HttpStatusCode.NotFound) return "unsupported";
            if (!response.IsSuccessStatusCode) return "unknown";
            using var document = JsonDocument.Parse(await Bounded(response, deadline.Token));
            if (document.RootElement.GetProperty("protocolVersion").GetInt32() != 1) return "unknown";
            if (action == "floor") return "floor:" + document.RootElement.GetProperty("revisionFloor").GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture);
            var state = document.RootElement.GetProperty("state").GetString();
            return state is "gate" or "refused" or "released" or "unknown" or "advanced" ? state : "unknown";
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return "unknown"; }
    }
    private static async Task<byte[]> Bounded(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength > 4096) throw new InvalidDataException();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var bytes = new byte[4097]; var n = 0; int read;
        while (n < bytes.Length && (read = await stream.ReadAsync(bytes.AsMemory(n), ct)) != 0) n += read;
        if (n > 4096) throw new InvalidDataException(); return bytes[..n];
    }
}
