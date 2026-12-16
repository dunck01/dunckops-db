using System.Net.Http.Json;
using System.Text.Json;
using DunckOps.Application.Interfaces;

namespace DunckOps.Infrastructure.Services;

public sealed class RemotePostgresBackupRunner(IServerAgentTunnelClient tunnel) : IRemotePostgresBackupRunner
{
    public Task<RemotePostgresBackupProof?> ExecuteAsync(RemotePostgresBackupTarget t, bool inspectOnly, CancellationToken ct) =>
        SendAsync(t, inspectOnly ? "inspect" : "start", ct);

    public Task<RemotePostgresBackupProof?> FenceUnstartedAsync(RemotePostgresBackupTarget t, CancellationToken ct) =>
        SendAsync(t, "fence-unstarted", ct);

    private Task<RemotePostgresBackupProof?> SendAsync(RemotePostgresBackupTarget t, string action, CancellationToken ct) =>
        tunnel.ExecuteAsync<RemotePostgresBackupProof?>(t.Source.Agent, TimeSpan.FromSeconds(55), async (http, token) =>
        {
            var s = t.Source;
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/remote-postgres/backups/" + action)
            {
                Content = JsonContent.Create(new
                {
                    t.BackupId, t.SourceContainerId, t.SourcePort,
                    source = new { s.Agent.CompanyId, s.Agent.ServerId, s.Agent.BindingId, s.Agent.AgentInstanceId,
                        s.OperationId, s.ProjectId, s.Name, s.Image, s.Major, s.Password }
                })
            };
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > 4096) return null;
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            var bytes = new byte[4097];
            var count = 0;
            int n;
            while (count < bytes.Length && (n = await stream.ReadAsync(bytes.AsMemory(count), token)) > 0) count += n;
            return count > 4096 ? null : JsonSerializer.Deserialize<RemotePostgresBackupProof>(bytes.AsSpan(0, count),
                new JsonSerializerOptions(JsonSerializerDefaults.Web) { MaxDepth = 4 });
        }, ct);
}
