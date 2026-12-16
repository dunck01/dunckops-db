using System;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;

namespace DunckOps.Infrastructure.Services;

public sealed class RemotePostgresSeeder(IServerAgentTunnelClient tunnel) : IRemotePostgresSeeder
{
    public Task<RemotePostgresSeedResult?> SeedAsync(RemotePostgresTarget s, CancellationToken ct) =>
        ExecutePostgresFixtureRequestAsync(s, "api/remote-postgres/seed", ct);

    public Task<RemotePostgresSeedResult?> InspectFixtureAsync(RemotePostgresTarget s, CancellationToken ct) =>
        ExecutePostgresFixtureRequestAsync(s, "api/remote-postgres/fixture", ct);

    private Task<RemotePostgresSeedResult?> ExecutePostgresFixtureRequestAsync(RemotePostgresTarget s, string path, CancellationToken ct) =>
        tunnel.ExecuteAsync<RemotePostgresSeedResult?>(s.Agent, TimeSpan.FromSeconds(35), async (http, token) =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path)
            {
                Content = JsonContent.Create(new
                {
                    source = new
                    {
                        s.Agent.CompanyId,
                        s.Agent.ServerId,
                        s.Agent.BindingId,
                        s.Agent.AgentInstanceId,
                        s.OperationId,
                        s.ProjectId,
                        s.Name,
                        s.Image,
                        s.Major,
                        s.Password
                    }
                })
            };
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > 4096) return null;
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            var bytes = new byte[4097];
            var count = 0;
            int n;
            while (count < bytes.Length && (n = await stream.ReadAsync(bytes.AsMemory(count), token)) > 0) count += n;
            return count > 4096 ? null : JsonSerializer.Deserialize<RemotePostgresSeedResult>(bytes.AsSpan(0, count),
                new JsonSerializerOptions(JsonSerializerDefaults.Web) { MaxDepth = 4 });
        }, ct);
}
