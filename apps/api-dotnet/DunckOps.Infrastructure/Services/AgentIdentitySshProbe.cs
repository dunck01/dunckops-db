using System.Net.Http.Json;
using System.Text;
using System.Text.RegularExpressions;
using Renci.SshNet;

namespace DunckOps.Infrastructure.Services;

// Internal read-only probe. Success alone does not activate a binding or authorize operations.
internal static class AgentIdentitySshProbe
{
    private static readonly SemaphoreSlim Gate = new(8, 8);
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(20);
    private const uint RemoteAgentPort = 8080;

    public static async Task<bool> VerifyAsync(string host, int port, string user, string privateKey,
        string fingerprint, string agentKey, Guid expectedAgentId, AgentIdentityChallengeVerifier.Challenge challenge,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(host) || host.Length > 255 || host != host.Trim() || host.Any(char.IsControl) ||
            port is < 1 or > 65535 || string.IsNullOrWhiteSpace(user) || user.Length > 128 || user.Any(char.IsControl) ||
            string.IsNullOrWhiteSpace(privateKey) || privateKey.Length > 32768 ||
            fingerprint is null || !Regex.IsMatch(fingerprint, @"\ASHA256:[A-Za-z0-9+/]{43}\z", RegexOptions.CultureInvariant) ||
            agentKey is null || !Regex.IsMatch(agentKey, @"\A[A-Za-z0-9+/]{43}=\z", RegexOptions.CultureInvariant) ||
            expectedAgentId == Guid.Empty || challenge is null)
            return false;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(Deadline);
        var acquired = false;
        try
        {
            await Gate.WaitAsync(deadline.Token);
            acquired = true;
            using var keyStream = new MemoryStream(Encoding.UTF8.GetBytes(privateKey));
            using var keyFile = new PrivateKeyFile(keyStream);
            var connection = new ConnectionInfo(await ServerSshDestinationPolicy.ResolveAsync(host, deadline.Token), port, user, new PrivateKeyAuthenticationMethod(user, keyFile)) { Timeout = Deadline };
            using var ssh = new SshClient(connection);
            ssh.HostKeyReceived += (_, e) => e.CanTrust = string.Equals("SHA256:" + e.FingerPrintSHA256, fingerprint, StringComparison.Ordinal);
            await ssh.ConnectAsync(deadline.Token);
            using var tunnel = new ForwardedPortLocal("127.0.0.1", 0, "127.0.0.1", RemoteAgentPort);
            ssh.AddForwardedPort(tunnel);
            tunnel.Start();
            using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false };
            using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{tunnel.BoundPort}/api/agent-identity/challenge");
            request.Headers.Add("X-Agent-Key", agentKey);
            request.Content = JsonContent.Create(challenge);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > 4096) return false;
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            var bytes = new byte[4097];
            var length = 0;
            int read;
            while (length < bytes.Length && (read = await stream.ReadAsync(bytes.AsMemory(length), deadline.Token)) > 0)
                length += read;
            return length <= 4096 && AgentIdentityChallengeVerifier.Matches(bytes.AsMemory(0, length), challenge, expectedAgentId);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Do not expose SSH, HTTP, provider or credential details to callers.
            return false;
        }
        finally
        {
            if (acquired) Gate.Release();
        }
    }
}
