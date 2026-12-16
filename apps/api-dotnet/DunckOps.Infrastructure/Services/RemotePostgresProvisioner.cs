using System.Net.Http.Json;
using System.Text.Json;
using DunckOps.Application.Interfaces;

namespace DunckOps.Infrastructure.Services;

public sealed class RemotePostgresProvisioner(IServerAgentTunnelClient tunnel) : IRemotePostgresProvisioner
{
    public Task<RemotePostgresProof?> ExecuteAsync(RemotePostgresTarget t, bool inspectOnly, CancellationToken ct) =>
        tunnel.ExecuteAsync<RemotePostgresProof?>(t.Agent, TimeSpan.FromSeconds(inspectOnly ? 35 : 100), async (http, token) =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, inspectOnly ? "api/remote-postgres/inspect" : "api/remote-postgres/create")
            {
                Content = JsonContent.Create(new
                {
                    t.OperationId, t.ProjectId, t.Agent.CompanyId, t.Agent.ServerId, t.Agent.BindingId, t.Agent.AgentInstanceId,
                    t.Name, t.Image, t.Major, t.Password, t.IncludeSchema
                })
            };
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > 32768) return null;
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            var bytes = new byte[32769];
            var count = 0;
            int read;
            while (count < bytes.Length && (read = await stream.ReadAsync(bytes.AsMemory(count), token)) > 0) count += read;
            if (count > 32768) return null;
            return JsonSerializer.Deserialize<RemotePostgresProof>(bytes.AsSpan(0, count), new JsonSerializerOptions
                { PropertyNameCaseInsensitive = true, MaxDepth = 8 });
        }, ct);
}
