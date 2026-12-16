using System;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;

namespace DunckOps.Infrastructure.Services;

public sealed class RemotePostgresRestoreRunner(IServerAgentTunnelClient tunnel) : IRemotePostgresRestoreRunner
{
    public Task<RemotePostgresRestoreProof?> ExecuteAsync(RemotePostgresRestoreTarget t, bool inspectOnly, CancellationToken ct) =>
        tunnel.ExecuteAsync<RemotePostgresRestoreProof?>(t.Source.Agent, TimeSpan.FromSeconds(85), async (http, token) =>
        {
            var s = t.Source;
            using var request = new HttpRequestMessage(HttpMethod.Post, inspectOnly ? "api/remote-postgres/restores/inspect" : "api/remote-postgres/restores/start")
            {
                Content = JsonContent.Create(new
                {
                    t.RestoreId,
                    t.BackupId,
                    t.TargetName,
                    t.NewTargetPassword,
                    t.ExpectedManifestSha256,
                    t.ExpectedFixtureCount,
                    t.ExpectedFixtureChecksumMd5,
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
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > 8192)
            {
                Console.Error.WriteLine($"[restore-runner-http-error] status={(int)response.StatusCode}");
                return null;
            }
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            var bytes = new byte[8193];
            var count = 0;
            int n;
            while (count < bytes.Length && (n = await stream.ReadAsync(bytes.AsMemory(count), token)) > 0) count += n;
            return count > 8192 ? null : JsonSerializer.Deserialize<RemotePostgresRestoreProof>(bytes.AsSpan(0, count),
                new JsonSerializerOptions(JsonSerializerDefaults.Web) { MaxDepth = 5 });
        }, ct);
}
