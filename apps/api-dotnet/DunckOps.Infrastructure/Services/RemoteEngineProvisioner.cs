using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;

namespace DunckOps.Infrastructure.Services;

public sealed class RemoteEngineProvisioner(IServerAgentTunnelClient tunnel) : IRemoteEngineProvisioner
{
    public Task<DockerEngineContainerResult> CreateAsync(ServerAgentExecutionTarget target, DockerEngineContainerRequest request, CancellationToken ct) =>
        tunnel.ExecuteAsync(target, TimeSpan.FromMinutes(30), async (http, token) =>
        {
            // No retries: a lost response may follow a created container. The caller keeps the reconciliation evidence.
            using var response = await http.PostAsJsonAsync("api/engine-instances/create", request, token);
            if (!response.IsSuccessStatusCode)
            {
                var code = "docker_agent.provisioning_rejected";
                var cleanupConfirmed = false;
                try
                {
                    using var failure = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(token), cancellationToken: token);
                    cleanupConfirmed = request.OperationId is { } expected
                        && failure.RootElement.TryGetProperty("operationId", out var owner) && owner.GetString() == expected.ToString("N")
                        && failure.RootElement.TryGetProperty("cleanupCompleted", out var cleanup) && cleanup.ValueKind == JsonValueKind.True;
                    if (failure.RootElement.TryGetProperty("code", out var field) && field.ValueKind == JsonValueKind.String &&
                        field.GetString() is { } safe && Regex.IsMatch(safe, @"^provisioning\.[a-z_]{1,100}$"))
                        code = safe;
                }
                catch (JsonException) { }
                throw new EngineProvisioningFailureException(code, cleanupConfirmed);
            }
            var result = await response.Content.ReadFromJsonAsync<DockerEngineContainerResult>(cancellationToken: token);
            if (result is null || string.IsNullOrWhiteSpace(result.TargetVersion) || !Regex.IsMatch(result.ContainerId ?? "", "^[a-f0-9]{64}$"))
                throw new ServiceUnavailableException(DunckOps.Application.Common.Helpers.LocalizedText.Select(
                    "Agente remoto não confirmou o banco criado.", "The remote agent did not confirm the created database."), "docker_agent.invalid_provisioning_proof");
            return result;
        }, ct);

    public Task CleanupAsync(ServerAgentExecutionTarget target, DockerEngineContainerResult result, Guid companyId, CancellationToken ct) =>
        tunnel.ExecuteAsync(target, TimeSpan.FromMinutes(5), async (http, token) =>
        {
            using var response = await http.PostAsJsonAsync("api/engine-instances/cleanup",
                new { result.ContainerId, result.VolumeName, result.OperationId, companyId }, token);
            if (!response.IsSuccessStatusCode)
                throw new ServiceUnavailableException(DunckOps.Application.Common.Helpers.LocalizedText.Select(
                    "Falha na compensação do banco no servidor remoto.", "Cleanup of the database on the remote server failed."), "docker_agent.provisioning_cleanup_failed");
            return true;
        }, ct);

    public Task RemoveAsync(ServerAgentExecutionTarget target, string containerName, CancellationToken ct)
    {
        if (!Regex.IsMatch(containerName, @"\A[a-zA-Z0-9][a-zA-Z0-9_.-]{0,255}\z"))
            throw new ArgumentException("Invalid container name.");
        return tunnel.ExecuteAsync(target, TimeSpan.FromMinutes(5), async (http, token) =>
        {
            using var stop = await http.PostAsync($"api/containers/{containerName}/stop", null, token);
            using var remove = stop.IsSuccessStatusCode || stop.StatusCode == System.Net.HttpStatusCode.NotModified
                ? await http.DeleteAsync($"api/containers/{containerName}?removeVolumes=true", token) : stop;
            if (!remove.IsSuccessStatusCode)
                throw new ServiceUnavailableException(DunckOps.Application.Common.Helpers.LocalizedText.Select(
                    "O agente do servidor remoto não removeu o contêiner do banco.", "The remote server agent did not remove the database container."), "docker_agent.remote_remove_failed");
            return true;
        }, ct);
    }
}
