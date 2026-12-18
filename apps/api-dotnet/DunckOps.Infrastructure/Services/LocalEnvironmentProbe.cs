using System.Net.Http.Json;
using DunckOps.Application.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace DunckOps.Infrastructure.Services;

public sealed class LocalEnvironmentProbe : ILocalEnvironmentProbe
{
    private readonly IConfiguration _configuration;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<LocalEnvironmentProbe> _logger;

    public LocalEnvironmentProbe(
        IConfiguration configuration,
        IHttpClientFactory httpClientFactory,
        ILogger<LocalEnvironmentProbe> logger)
    {
        _configuration = configuration;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public async Task<LocalEnvironmentStatusDto> GetStatusAsync(CancellationToken cancellationToken)
    {
        var enabled = string.Equals(_configuration["LOCAL_ENVIRONMENT_ENABLED"], "true", StringComparison.OrdinalIgnoreCase);
        if (!enabled)
        {
            var disabled = new LocalDependencyStatus("disabled", "Modo local Docker não está habilitado neste processo.");
            return new LocalEnvironmentStatusDto(false, false, disabled, disabled, disabled, disabled);
        }

        var dockerAgent = await CheckDockerAgentAsync(cancellationToken);
        var backupRuntime = dockerAgent.Status == "healthy"
            ? await CheckBackupRuntimeAsync(cancellationToken)
            : new LocalDependencyStatus("unhealthy", "Docker Agent indisponível; runtime de backup não pode ser verificado.");
        // Installations without the bundled MinIO keep backups on the local disk: nothing to probe.
        var minio = DunckOps.Application.Common.Helpers.StorageFallbackHelper.IsBundledMinioEnabled(_configuration)
            ? await CheckMinioAsync(cancellationToken)
            : new LocalDependencyStatus("disabled", "MinIO embutido não instalado; o storage padrão é o disco local.");
        var postgresDemo = dockerAgent.Status == "healthy"
            ? await CheckPostgresDemoAsync(cancellationToken)
            : new LocalDependencyStatus("unhealthy", "Docker Agent indisponível; PostgreSQL demo não pode ser verificado.");

        var ready = new[] { dockerAgent, backupRuntime, minio, postgresDemo }.All(item => item.Status is "healthy" or "disabled");
        return new LocalEnvironmentStatusDto(enabled, ready, dockerAgent, backupRuntime, minio, postgresDemo);
    }

    private async Task<LocalDependencyStatus> CheckDockerAgentAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var client = CreateDockerAgentClient();
            var response = await client.GetAsync("/health", cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return new LocalDependencyStatus("healthy", "Docker Agent pronto.");
            }

            return new LocalDependencyStatus("unhealthy", $"Docker Agent respondeu HTTP {(int)response.StatusCode}.");
        }
        catch (Exception ex) when (IsNetworkError(ex, cancellationToken))
        {
            return new LocalDependencyStatus("unhealthy", "Docker Agent fora do ar. Certifique-se de que o serviço 'docker-agent' está em execução.");
        }
    }

    private async Task<LocalDependencyStatus> CheckBackupRuntimeAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var client = CreateDockerAgentClient();
            var response = await client.GetAsync("/api/backup-runtime/status", cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return new LocalDependencyStatus("unhealthy", $"Runtime gerenciado respondeu HTTP {(int)response.StatusCode}.");
            }

            var payload = await response.Content.ReadFromJsonAsync<BackupRuntimeStatusResponse>(cancellationToken: cancellationToken);
            return payload?.Available == true
                ? new LocalDependencyStatus("healthy", $"Imagem {payload.Image} pronta.")
                : new LocalDependencyStatus("unhealthy", $"Imagem de runtime '{payload?.Image ?? "dunckops-backup-runtime:latest"}' ausente. Certifique-se de que a imagem foi construída.");
        }
        catch (Exception ex) when (IsNetworkError(ex, cancellationToken))
        {
            return new LocalDependencyStatus("unhealthy", "Não foi possível verificar a imagem de runtime gerenciado.");
        }
    }

    private async Task<LocalDependencyStatus> CheckMinioAsync(CancellationToken cancellationToken)
    {
        var endpoint = _configuration["LOCAL_MINIO_ENDPOINT"] ?? "http://minio:9000";
        try
        {
            using var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(3);
            var response = await client.GetAsync($"{endpoint.TrimEnd('/')}/minio/health/ready", cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return new LocalDependencyStatus("healthy", "MinIO pronto.");
            }

            return new LocalDependencyStatus("unhealthy", $"MinIO respondeu HTTP {(int)response.StatusCode}.");
        }
        catch (Exception ex) when (IsNetworkError(ex, cancellationToken))
        {
            _logger.LogWarning(ex, "Local MinIO health check failed");
            return new LocalDependencyStatus("unhealthy", "MinIO local fora do ar. Confira serviços minio e minio-init.");
        }
    }

    private async Task<LocalDependencyStatus> CheckPostgresDemoAsync(CancellationToken cancellationToken)
    {
        var expected = _configuration["LOCAL_POSTGRES_DEMO_HOST"] ?? "postgres-demo";
        try
        {
            using var client = CreateDockerAgentClient();
            var containers = await client.GetFromJsonAsync<List<DockerContainerItem>>("/api/containers", cancellationToken);
            var container = containers?.FirstOrDefault(item =>
                item.Name.Contains(expected, StringComparison.OrdinalIgnoreCase) ||
                item.Name.Contains("postgres-demo", StringComparison.OrdinalIgnoreCase));

            return container is null
                ? new LocalDependencyStatus("unhealthy", "PostgreSQL demo não encontrado no Docker Agent.")
                : new LocalDependencyStatus("healthy", "PostgreSQL demo detectado.");
        }
        catch (Exception ex) when (IsNetworkError(ex, cancellationToken))
        {
            _logger.LogWarning(ex, "Local Postgres demo health check failed");
            return new LocalDependencyStatus("unhealthy", "Não foi possível verificar PostgreSQL demo.");
        }
    }

    private HttpClient CreateDockerAgentClient()
    {
        var client = _httpClientFactory.CreateClient();
        client.BaseAddress = new Uri(_configuration["DOCKER_AGENT_URL"] ?? "http://docker-agent:8080");
        client.Timeout = TimeSpan.FromSeconds(5);
        var agentKey = _configuration["DOCKER_AGENT_KEY"];
        if (string.IsNullOrWhiteSpace(agentKey))
        {
            throw new InvalidOperationException("DOCKER_AGENT_KEY must be configured.");
        }

        client.DefaultRequestHeaders.Add("X-Agent-Key", agentKey);
        return client;
    }

    private static bool IsNetworkError(Exception ex, CancellationToken cancellationToken)
    {
        if (ex is HttpRequestException) return true;
        return ex is TaskCanceledException && !cancellationToken.IsCancellationRequested;
    }

    private sealed record BackupRuntimeStatusResponse(bool Available, string Image, string? Message);
    private sealed record DockerContainerItem(string Id, string Name, string Image, string Ports, string? IpAddress);
}
