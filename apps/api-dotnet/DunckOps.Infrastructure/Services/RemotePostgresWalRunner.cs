using System.Net.Http.Json;
using System.Text.Json;
using DunckOps.Application.Interfaces;

namespace DunckOps.Infrastructure.Services;

public sealed class RemotePostgresWalRunner(IServerAgentTunnelClient tunnel) : IRemotePostgresWalRunner
{
    private static object Body(RemotePostgresWalTarget t, Guid? backupId = null, string? nativeName = null, string? binding = null, Guid? archiveId = null)
    {
        var s = t.Source;
        return new { t.ProtectionId, t.SourceContainerId, t.SourcePort, backupId, nativeName, bindingSha256 = binding, archiveId,
            source = new { s.Agent.CompanyId, s.Agent.ServerId, s.Agent.BindingId, s.Agent.AgentInstanceId,
                s.OperationId, s.ProjectId, s.Name, s.Image, s.Major, s.Password } };
    }

    public Task<RemotePostgresWalProof?> ExecuteAsync(RemotePostgresWalTarget t, bool inspectOnly, CancellationToken ct) =>
        SendAsync(t, inspectOnly ? "inspect" : "start", ct);
    public Task<RemotePostgresWalProof?> StopAsync(RemotePostgresWalTarget t, CancellationToken ct) => SendAsync(t, "stop", ct);
    public Task<RemotePostgresWalProof?> FenceUnstartedAsync(RemotePostgresWalTarget t, CancellationToken ct) => SendAsync(t, "fence-unstarted", ct);
    public Task<RemotePostgresWalRange?> ReadWalRangeAsync(RemotePostgresWalTarget t, Guid backupId, CancellationToken ct) =>
        tunnel.ExecuteAsync<RemotePostgresWalRange?>(t.Source.Agent, TimeSpan.FromSeconds(40), async (http, token) =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/remote-postgres/protection/wal-range")
                { Content = JsonContent.Create(Body(t, backupId)) };
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > 1024) return null;
            return await response.Content.ReadFromJsonAsync<RemotePostgresWalRange>(token);
        }, ct);
    private Task<RemotePostgresWalProof?> SendAsync(RemotePostgresWalTarget t, string action, CancellationToken ct) =>
        tunnel.ExecuteAsync<RemotePostgresWalProof?>(t.Source.Agent, TimeSpan.FromSeconds(40), async (http, token) =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/remote-postgres/protection/" + action)
                { Content = JsonContent.Create(Body(t)) };
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > 8192) return null;
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            var bytes = new byte[8193]; var count = 0; int n;
            while (count < bytes.Length && (n = await stream.ReadAsync(bytes.AsMemory(count), token)) > 0) count += n;
            return count > 8192 ? null : JsonSerializer.Deserialize<RemotePostgresWalProof>(bytes.AsSpan(0, count), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }, ct);

    public Task ReadArchiveAsync(RemotePostgresWalTarget t, Guid archiveId, Guid? backupId, string nativeName, string bindingSha256,
        Func<Stream, CancellationToken, Task> consume, CancellationToken ct) =>
        tunnel.ExecuteAsync(t.Source.Agent, TimeSpan.FromMinutes(10), async (http, token) =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/remote-postgres/protection/archive")
                { Content = JsonContent.Create(Body(t, backupId, nativeName, bindingSha256, archiveId)) };
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            await consume(stream, token);
            return true;
        }, ct);
}
