using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace DunckOps.Infrastructure.Runners;

public partial class DockerAgentRunner : IDockerAgentRunner
{
    private readonly HttpClient _httpClient;
    private readonly IApplicationDbContext _dbContext;
    private readonly ILogger<DockerAgentRunner> _logger;
    private readonly IEngineProvisioningCapabilities _provisioningCapabilities;
    private readonly IEncryptionService _encryption;

    public DockerAgentRunner(IConfiguration configuration, IApplicationDbContext dbContext, ILogger<DockerAgentRunner> logger, IEncryptionService encryption)
    {
        var agentKey = configuration["DOCKER_AGENT_KEY"];
        if (string.IsNullOrWhiteSpace(agentKey))
        {
            throw new InvalidOperationException("DOCKER_AGENT_KEY must be configured.");
        }

        var timeoutMinutes = 720;
        var configuredTimeout = configuration["DOCKER_AGENT_TIMEOUT_MINUTES"];
        if (int.TryParse(configuredTimeout, out var parsedTimeout))
        {
            timeoutMinutes = parsedTimeout;
        }

        _httpClient = new HttpClient
        {
            BaseAddress = new Uri(configuration["DOCKER_AGENT_URL"] ?? "http://docker-agent:8080"),
            Timeout = timeoutMinutes <= 0 ? Timeout.InfiniteTimeSpan : TimeSpan.FromMinutes(timeoutMinutes)
        };
        _httpClient.DefaultRequestHeaders.Add("X-Agent-Key", agentKey);
        _provisioningCapabilities = new DunckOps.Infrastructure.Services.EngineProvisioningCapabilities(_httpClient, configuration);
        _dbContext = dbContext;
        _encryption = encryption;
        _logger = logger;
    }

    public async Task<IEnumerable<DockerContainerDto>> ListContainersAsync(bool all, CancellationToken cancellationToken)
    {
        try
        {
            var url = all ? "/api/containers?all=true" : "/api/containers";
            var response = await _httpClient.GetAsync(url, cancellationToken);
            await EnsureSuccessOrThrowAsync(response);

            var containers = await response.Content.ReadFromJsonAsync<IEnumerable<DockerContainerDto>>(cancellationToken: cancellationToken);
            return containers ?? Array.Empty<DockerContainerDto>();
        }
        catch (Exception ex) when (IsDockerAgentConnectivityError(ex, cancellationToken))
        {
            _logger.LogWarning(ex, "Docker Agent is unavailable while listing containers");
            throw DockerAgentUnavailable(ex);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Docker Agent returned an invalid containers payload");
            throw new ServiceUnavailableException(
                LocalizedText.Select("O Docker Agent retornou uma resposta inválida. Atualize/reinicie o agente e tente novamente.", "The Docker Agent returned an invalid response. Update/restart the agent and try again."),
                "docker_agent.invalid_response",
                ex);
        }
    }

    public async Task<IReadOnlyList<PostgresRuntimeVersionDto>> GetPostgresRuntimeVersionsAsync(CancellationToken cancellationToken)
    {
        try
        {
            var response = await _httpClient.GetAsync("/api/postgres/versions", cancellationToken);
            await EnsureSuccessOrThrowAsync(response);
            return await response.Content.ReadFromJsonAsync<IReadOnlyList<PostgresRuntimeVersionDto>>(cancellationToken: cancellationToken)
                ?? Array.Empty<PostgresRuntimeVersionDto>();
        }
        catch (Exception ex) when (IsDockerAgentConnectivityError(ex, cancellationToken))
        {
            _logger.LogWarning(ex, "Docker Agent is unavailable while listing PostgreSQL runtime versions");
            throw DockerAgentUnavailable(ex);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Docker Agent returned an invalid PostgreSQL runtime versions payload");
            throw new ServiceUnavailableException(
                LocalizedText.Select("O Docker Agent retornou uma resposta inválida ao listar as versões do PostgreSQL.", "The Docker Agent returned an invalid response while listing PostgreSQL versions."),
                "docker_agent.invalid_postgres_versions_response",
                ex);
        }
    }

    public async Task<IReadOnlyDictionary<string, string>> GetContainerEnvAsync(string containerId, CancellationToken cancellationToken)
    {
        try
        {
            var response = await _httpClient.GetAsync($"/api/containers/{containerId}/env", cancellationToken);
            await EnsureSuccessOrThrowAsync(response);

            var env = await response.Content.ReadFromJsonAsync<IReadOnlyDictionary<string, string>>(cancellationToken: cancellationToken);
            return env ?? new Dictionary<string, string>();
        }
        catch (Exception ex) when (IsDockerAgentConnectivityError(ex, cancellationToken))
        {
            _logger.LogWarning(ex, "Docker Agent is unavailable while getting container environment variables");
            throw DockerAgentUnavailable(ex);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Docker Agent returned an invalid environment payload");
            throw new ServiceUnavailableException(
                LocalizedText.Select("O Docker Agent retornou uma resposta inválida. Atualize/reinicie o agente e tente novamente.", "The Docker Agent returned an invalid response. Update/restart the agent and try again."),
                "docker_agent.invalid_response",
                ex);
        }
    }

    public async Task<RunnerResult> RunBackupRuntimeCommandAsync(string command, IReadOnlyDictionary<string, string> environment, CancellationToken cancellationToken)
    {
        try
        {
            var payload = new BackupRuntimeCommandRequest(command, environment);
            var response = await _httpClient.PostAsJsonAsync("/api/backup-runtime/run", payload, cancellationToken);
            await EnsureSuccessOrThrowAsync(response);

            var result = await response.Content.ReadFromJsonAsync<BackupRuntimeCommandResponse>(cancellationToken: cancellationToken);
            if (result is null)
            {
                throw new ServiceUnavailableException(
                    LocalizedText.Select("O Docker Agent retornou uma resposta vazia ao executar o runtime de backup.", "The Docker Agent returned an empty response while running the backup runtime."),
                    "docker_agent.empty_backup_runtime_response");
            }

            return new RunnerResult(result.ExitCode, result.StdOut ?? string.Empty, result.StdErr ?? string.Empty, string.Empty);
        }
        catch (Exception ex) when (IsDockerAgentConnectivityError(ex, cancellationToken))
        {
            _logger.LogError(ex, "Docker Agent connectivity failure while running backup runtime command");
            throw DockerAgentUnavailable(ex);
        }
        catch (ServiceUnavailableException ex)
        {
            _logger.LogError(ex, "Docker Agent returned error response while running backup runtime command");
            throw;
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "Docker Agent returned an invalid backup runtime payload");
            throw new ServiceUnavailableException(
                LocalizedText.Select("O Docker Agent retornou uma resposta inválida ao executar o runtime de backup.", "The Docker Agent returned an invalid response while running the backup runtime."),
                "docker_agent.invalid_backup_runtime_response",
                ex);
        }
    }

    public async Task<DockerPostgresCloneResult> CreatePostgresCloneAsync(DockerPostgresCloneRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var response = await _httpClient.PostAsJsonAsync("/api/postgres-clones", request, cancellationToken);
            if (response.StatusCode == System.Net.HttpStatusCode.Conflict)
            {
                var problem = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: cancellationToken);
                if (problem.TryGetProperty("title", out var title) && title.GetString() == "postgres.clone_target_stopped")
                    throw new DunckOps.Domain.Exceptions.BusinessException(LocalizedText.Select(
                        "O container de destino parou durante o restore.",
                        "The target container stopped during the restore."), "postgres.clone_target_stopped");
            }
            await EnsureSuccessOrThrowAsync(response);

            var result = await response.Content.ReadFromJsonAsync<DockerPostgresCloneResult>(cancellationToken: cancellationToken);
            if (result is null)
            {
                throw new ServiceUnavailableException(
                    LocalizedText.Select("O Docker Agent retornou uma resposta vazia ao criar branch PostgreSQL.", "The Docker Agent returned an empty response while creating the PostgreSQL branch."),
                    "docker_agent.empty_clone_response");
            }

            return result;
        }
        catch (Exception ex) when (IsDockerAgentConnectivityError(ex, cancellationToken))
        {
            _logger.LogWarning(ex, "Docker Agent is unavailable while creating PostgreSQL clone");
            throw DockerAgentUnavailable(ex);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Docker Agent returned an invalid clone payload");
            throw new ServiceUnavailableException(
                LocalizedText.Select("O Docker Agent retornou uma resposta inválida ao criar branch PostgreSQL.", "The Docker Agent returned an invalid response while creating the PostgreSQL branch."),
                "docker_agent.invalid_clone_response",
                ex);
        }
    }

    public async Task<PostgresImportPreflightResult> PreflightPostgresImportAsync(PostgresImportConnection source, CancellationToken cancellationToken)
    {
        try
        {
            var response = await _httpClient.PostAsJsonAsync("/api/postgres-imports/preflight", source, cancellationToken);
            await EnsureSuccessOrThrowAsync(response);
            return await response.Content.ReadFromJsonAsync<PostgresImportPreflightResult>(cancellationToken: cancellationToken)
                ?? throw new ServiceUnavailableException(
                    LocalizedText.Select("O Docker Agent retornou uma resposta vazia na validação da origem PostgreSQL.", "The Docker Agent returned an empty response while validating the PostgreSQL source."),
                    "docker_agent.empty_postgres_import_preflight_response");
        }
        catch (Exception ex) when (IsDockerAgentConnectivityError(ex, cancellationToken))
        {
            _logger.LogWarning(ex, "Docker Agent is unavailable while validating PostgreSQL import source");
            throw DockerAgentUnavailable(ex);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Docker Agent returned an invalid PostgreSQL import preflight payload");
            throw new ServiceUnavailableException(
                LocalizedText.Select("O Docker Agent retornou uma resposta inválida ao validar a origem PostgreSQL.", "The Docker Agent returned an invalid response while validating the PostgreSQL source."),
                "docker_agent.invalid_postgres_import_preflight_response",
                ex);
        }
    }

    public async Task ExecutePostgresImportAsync(DockerPostgresImportRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var response = await _httpClient.PostAsJsonAsync("/api/postgres-imports/execute", request, cancellationToken);
            await EnsureSuccessOrThrowAsync(response);
        }
        catch (Exception ex) when (IsDockerAgentConnectivityError(ex, cancellationToken))
        {
            _logger.LogWarning(ex, "Docker Agent is unavailable while importing PostgreSQL database");
            throw DockerAgentUnavailable(ex);
        }
    }

    public async Task<DockerPublishedEndpoint?> GetContainerPublishedEndpointAsync(string containerName, int internalPort, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(containerName) || internalPort is < 1 or > 65535) return null;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            using var response = await _httpClient.GetAsync(
                $"/api/containers/{Uri.EscapeDataString(containerName)}/published-endpoint?internalPort={internalPort}",
                cts.Token);
            if (response.StatusCode != System.Net.HttpStatusCode.OK) return null;
            return await response.Content.ReadFromJsonAsync<DockerPublishedEndpoint>(cancellationToken: cts.Token);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public async Task StopAndRemoveContainerAsync(string containerName, bool removeVolumes = false, CancellationToken cancellationToken = default)
    {
        var auditLog = new DockerAuditLog
        {
            Action = "StopAndRemove",
            Command = $"stop+rm {containerName} (volumes={removeVolumes})",
            ContainerId = containerName,
        };

        try
        {
            var stopResponse = await _httpClient.PostAsync($"/api/containers/{containerName}/stop", null, cancellationToken);
            await EnsureSuccessOrThrowAsync(stopResponse);

            var rmResponse = await _httpClient.DeleteAsync($"/api/containers/{containerName}?removeVolumes={removeVolumes}", cancellationToken);
            await EnsureSuccessOrThrowAsync(rmResponse);

            auditLog.Success = true;
        }
        catch (Exception ex) when (IsDockerAgentConnectivityError(ex, cancellationToken))
        {
            auditLog.Success = false;
            auditLog.ErrorMessage = ex.Message;
            _logger.LogWarning(ex, "Docker Agent is unavailable while removing container {Container}", containerName);
            throw DockerAgentUnavailable(ex);
        }
        catch (Exception ex)
        {
            auditLog.Success = false;
            auditLog.ErrorMessage = ex.Message;
            _logger.LogError(ex, "Docker StopAndRemove failed for container {Container}", containerName);
            throw;
        }
        finally
        {
            _dbContext.DockerAuditLogs.Add(auditLog);
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task RestartContainerAsync(string containerName, CancellationToken cancellationToken)
    {
        var auditLog = new DockerAuditLog
        {
            Action = "Restart",
            Command = $"restart {containerName}",
            ContainerId = containerName,
        };

        try
        {
            var response = await _httpClient.PostAsync($"/api/containers/{containerName}/restart", null, cancellationToken);
            await EnsureSuccessOrThrowAsync(response);
            auditLog.Success = true;
        }
        catch (Exception ex) when (IsDockerAgentConnectivityError(ex, cancellationToken))
        {
            auditLog.Success = false;
            auditLog.ErrorMessage = ex.Message;
            _logger.LogWarning(ex, "Docker Agent is unavailable while restarting container {Container}", containerName);
            throw DockerAgentUnavailable(ex);
        }
        catch (Exception ex)
        {
            auditLog.Success = false;
            auditLog.ErrorMessage = ex.Message;
            _logger.LogError(ex, "Docker Restart failed for container {Container}", containerName);
            throw;
        }
        finally
        {
            _dbContext.DockerAuditLogs.Add(auditLog);
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task StartContainerAsync(string containerName, CancellationToken cancellationToken)
    {
        var auditLog = new DockerAuditLog
        {
            Action = "StartContainer",
            Command = $"start {containerName}",
            ContainerId = containerName,
        };

        try
        {
            var response = await _httpClient.PostAsync($"/api/containers/{containerName}/start", null, cancellationToken);
            await EnsureSuccessOrThrowAsync(response);
            auditLog.Success = true;
        }
        catch (Exception ex) when (IsDockerAgentConnectivityError(ex, cancellationToken))
        {
            auditLog.Success = false;
            auditLog.ErrorMessage = ex.Message;
            _logger.LogWarning(ex, "Docker Agent is unavailable while starting container {Container}", containerName);
            throw DockerAgentUnavailable(ex);
        }
        catch (Exception ex)
        {
            auditLog.Success = false;
            auditLog.ErrorMessage = ex.Message;
            _logger.LogError(ex, "Docker Start failed for container {Container}", containerName);
            throw;
        }
        finally
        {
            _dbContext.DockerAuditLogs.Add(auditLog);
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task DeleteVolumeAsync(string volumeName, CancellationToken cancellationToken)
    {
        var auditLog = new DockerAuditLog
        {
            Action = "DeleteVolume",
            Command = $"volume rm {volumeName}",
        };

        try
        {
            var response = await _httpClient.DeleteAsync($"/api/volumes/{volumeName}", cancellationToken);
            await EnsureSuccessOrThrowAsync(response);
            auditLog.Success = true;
        }
        catch (Exception ex) when (IsDockerAgentConnectivityError(ex, cancellationToken))
        {
            auditLog.Success = false;
            auditLog.ErrorMessage = ex.Message;
            _logger.LogWarning(ex, "Docker Agent is unavailable while deleting volume {Volume}", volumeName);
            throw DockerAgentUnavailable(ex);
        }
        catch (Exception ex)
        {
            auditLog.Success = false;
            auditLog.ErrorMessage = ex.Message;
            _logger.LogError(ex, "Docker DeleteVolume failed for volume {Volume}", volumeName);
            throw;
        }
        finally
        {
            _dbContext.DockerAuditLogs.Add(auditLog);
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task PurgeLocalBackupPathAsync(string relativePath, CancellationToken cancellationToken)
    {
        var auditLog = new DockerAuditLog { Action = "PurgeLocalBackupPath", Command = $"rm -rf /backups/{relativePath}" };
        try
        {
            var response = await _httpClient.PostAsJsonAsync("/api/local-backups/purge", new { path = relativePath }, cancellationToken);
            await EnsureSuccessOrThrowAsync(response);
            auditLog.Success = true;
        }
        catch (HttpRequestException ex)
        {
            auditLog.Success = false;
            auditLog.ErrorMessage = ex.Message;
            throw DockerAgentUnavailable(ex);
        }
        catch (Exception ex)
        {
            auditLog.Success = false;
            auditLog.ErrorMessage = ex.Message;
            throw;
        }
        finally
        {
            _dbContext.DockerAuditLogs.Add(auditLog);
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<RunnerResult> ExecInContainerAsync(string containerName, string[] command, string? user = null, CancellationToken cancellationToken = default)
    {
        var commandString = string.Join(" ", command);
        var auditLog = new DockerAuditLog
        {
            Action = "ExecInContainer",
            Command = $"exec {containerName} {commandString}",
            ContainerId = containerName,
        };

        try
        {
            var payload = new { Command = command, User = user };
            var json = JsonSerializer.Serialize(payload);
            var content = new StringContent(json, Encoding.UTF8);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            var response = await _httpClient.PostAsync($"/api/containers/{containerName}/exec", content, cancellationToken);
            await EnsureSuccessOrThrowAsync(response);

            var responseContent = await response.Content.ReadAsStringAsync(cancellationToken);
            using var resultDocument = JsonDocument.Parse(responseContent);
            if (!resultDocument.RootElement.TryGetProperty("exitCode", out var exitCode) ||
                !exitCode.TryGetInt32(out _))
                throw new InvalidDataException("Docker agent returned an invalid container execution result.");
            var result = JsonSerializer.Deserialize<ContainerExecResult>(responseContent,
                new JsonSerializerOptions(JsonSerializerDefaults.Web));

            auditLog.Success = result?.ExitCode == 0;
            auditLog.ErrorMessage = result?.ExitCode != 0 ? result?.StdErr : null;

            return new RunnerResult(
                result?.ExitCode ?? 1,
                result?.StdOut ?? string.Empty,
                result?.StdErr ?? string.Empty,
                string.Empty
            );
        }
        catch (Exception ex) when (IsDockerAgentConnectivityError(ex, cancellationToken))
        {
            auditLog.Success = false;
            auditLog.ErrorMessage = ex.Message;
            _logger.LogWarning(ex, "Docker Agent is unavailable while executing command in container {Container}", containerName);
            throw DockerAgentUnavailable(ex);
        }
        catch (ServiceUnavailableException)
        {
            auditLog.Success = false;
            throw;
        }
        catch (Exception ex)
        {
            auditLog.Success = false;
            auditLog.ErrorMessage = ex.Message;
            _logger.LogError(ex, "Docker Exec failed in container {Container}", containerName);
            throw;
        }
        finally
        {
            _dbContext.DockerAuditLogs.Add(auditLog);
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<DockerPostgresStandbyStatus> GetPostgresStandbyStatusAsync(string containerName, CancellationToken cancellationToken)
    {
        try
        {
            var response = await _httpClient.GetAsync($"/api/postgres-standby/{Uri.EscapeDataString(containerName)}/status", cancellationToken);
            await EnsureSuccessOrThrowAsync(response);
            return await response.Content.ReadFromJsonAsync<DockerPostgresStandbyStatus>(cancellationToken: cancellationToken)
                ?? throw new ServiceUnavailableException(
                    LocalizedText.Select("O Docker Agent retornou uma resposta vazia ao consultar o banco espelho.", "The Docker Agent returned an empty response while checking the mirror database."),
                    "docker_agent.empty_standby_status");
        }
        catch (Exception ex) when (IsDockerAgentConnectivityError(ex, cancellationToken))
        {
            _logger.LogWarning(ex, "Docker Agent is unavailable while reading delayed standby status for {Container}", containerName);
            throw DockerAgentUnavailable(ex);
        }
        catch (JsonException ex)
        {
            throw new ServiceUnavailableException(
                LocalizedText.Select("O Docker Agent retornou uma resposta inválida ao consultar o banco espelho.", "The Docker Agent returned an invalid response while checking the mirror database."),
                "docker_agent.invalid_standby_status",
                ex);
        }
    }

    public Task PausePostgresStandbyAsync(string containerName, CancellationToken cancellationToken)
        => PostStandbyActionAsync(containerName, "pause", null, cancellationToken);

    public Task ResumePostgresStandbyAsync(string containerName, CancellationToken cancellationToken)
        => PostStandbyActionAsync(containerName, "resume", null, cancellationToken);

    public Task UpdatePostgresStandbyDelayAsync(string containerName, string applyDelay, CancellationToken cancellationToken)
        => PostStandbyActionAsync(containerName, "delay", new { applyDelay }, cancellationToken);

    public Task PromotePostgresStandbyAsync(string containerName, string? recoveryTargetTime, bool catchUp, CancellationToken cancellationToken)
        => PostStandbyActionAsync(containerName, "promote", new { recoveryTargetTime, catchUp }, cancellationToken);

    private async Task PostStandbyActionAsync(string containerName, string action, object? payload, CancellationToken cancellationToken)
    {
        try
        {
            var path = $"/api/postgres-standby/{Uri.EscapeDataString(containerName)}/{action}";
            var response = payload is null
                ? await _httpClient.PostAsync(path, null, cancellationToken)
                : await _httpClient.PostAsJsonAsync(path, payload, cancellationToken);
            await EnsureSuccessOrThrowAsync(response);
        }
        catch (Exception ex) when (IsDockerAgentConnectivityError(ex, cancellationToken))
        {
            _logger.LogWarning(ex, "Docker Agent is unavailable while running delayed standby action {Action} on {Container}", action, containerName);
            throw DockerAgentUnavailable(ex);
        }
    }

    public async Task<SystemUpdateOperationDto> TriggerSystemUpdateAsync(string targetVersion, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _httpClient.PostAsJsonAsync("/api/system/update", new { targetVersion }, cancellationToken);
            if (response.StatusCode == System.Net.HttpStatusCode.Conflict)
                throw new ConflictException(LocalizedText.Select("Atualizacao em andamento ou alvo/instalacao incompatível. Verifique o status antes de tentar novamente.", "Update in progress or incompatible target/installation. Check the status before trying again."), "system.update_conflict");
            await EnsureSuccessOrThrowAsync(response);
            return await response.Content.ReadFromJsonAsync<SystemUpdateOperationDto>(cancellationToken: cancellationToken)
                ?? throw new InvalidOperationException("Docker Agent did not acknowledge the update operation.");
        }
        catch (Exception ex) when (IsDockerAgentConnectivityError(ex, cancellationToken))
        {
            _logger.LogWarning(ex, "Docker Agent is unavailable while triggering system update");
            throw DockerAgentUnavailable(ex);
        }
    }

    public async Task<SystemUpdateOperationDto> TriggerSystemRollbackAsync(string targetVersion, bool restoreControlDb, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _httpClient.PostAsJsonAsync("/api/system/rollback", new { targetVersion, restoreControlDb }, cancellationToken);
            if (response.StatusCode == System.Net.HttpStatusCode.Conflict)
                throw new ConflictException(LocalizedText.Select("Há uma atualização ou rollback em andamento, ou a versão escolhida não é anterior à instalada. Verifique o status e tente de novo.", "An update or rollback is in progress, or the chosen release is not older than the installed one. Check the status and try again."), "system.rollback_conflict");
            await EnsureSuccessOrThrowAsync(response);
            return await response.Content.ReadFromJsonAsync<SystemUpdateOperationDto>(cancellationToken: cancellationToken)
                ?? throw new InvalidOperationException("Docker Agent did not acknowledge the rollback operation.");
        }
        catch (Exception ex) when (IsDockerAgentConnectivityError(ex, cancellationToken))
        {
            _logger.LogWarning(ex, "Docker Agent is unavailable while triggering system rollback");
            throw DockerAgentUnavailable(ex);
        }
    }

    public async Task<string?> GetRollbackTargetAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var response = await _httpClient.GetAsync("/api/system/rollback-target", timeout.Token);
        // Agents older than the panel rollback do not know this route.
        if (response.StatusCode is System.Net.HttpStatusCode.NoContent or System.Net.HttpStatusCode.NotFound) return null;
        await EnsureSuccessOrThrowAsync(response);
        var body = await response.Content.ReadFromJsonAsync<RollbackTarget>(cancellationToken: timeout.Token);
        return body?.Version is { } version && System.Text.RegularExpressions.Regex.IsMatch(version, @"\A[0-9]+\.[0-9]+\.[0-9]+\z") ? version : null;
    }

    private sealed record RollbackTarget(string? Version);

    public async Task<SystemUpdateOperationDto?> GetSystemUpdateOperationAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var response = await _httpClient.GetAsync("/api/system/update-status", timeout.Token);
        await EnsureSuccessOrThrowAsync(response);
        if (response.StatusCode == System.Net.HttpStatusCode.NoContent) return null;
        return await response.Content.ReadFromJsonAsync<SystemUpdateOperationDto>(cancellationToken: timeout.Token);
    }

    public async Task<DunckOps.Application.Queries.Metrics.HostMetricSnapshotDto?> GetHostMetricsAsync(CancellationToken cancellationToken)
    {
        try
        {
            var response = await _httpClient.GetAsync("/api/system/metrics", cancellationToken);
            if (!response.IsSuccessStatusCode) return null;
            return await response.Content.ReadFromJsonAsync<DunckOps.Application.Queries.Metrics.HostMetricSnapshotDto>(cancellationToken: cancellationToken);
        }
        catch
        {
            return null;
        }
    }

    public async Task<DockerEngineContainerResult> CreateEngineContainerAsync(DockerEngineContainerRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var capabilities = await _provisioningCapabilities.GetAsync(request.CompanyId, cancellationToken);
            var copying = !string.IsNullOrWhiteSpace(request.SourceConnectionString);
            if (capabilities is null || !capabilities.TryGetValue(request.Engine, out var capability)
                || capability is null || (copying ? !capability.LogicalCopy : !capability.EmptyProvisioning))
                throw new DunckOps.Application.Common.Exceptions.EngineProvisioningFailureException("provisioning.capability_unavailable", true);
            using var response = await _httpClient.PostAsJsonAsync("/api/engine-instances/create", request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var code = "docker_agent.provisioning_rejected";
                var cleanupConfirmed = false;
                try
                {
                    using var failure = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
                    cleanupConfirmed = request.OperationId is { } expected
                        && failure.RootElement.TryGetProperty("operationId", out var owner) && owner.GetString() == expected.ToString("N")
                        && failure.RootElement.TryGetProperty("cleanupCompleted", out var cleanup) && cleanup.ValueKind == JsonValueKind.True;
                    if (failure.RootElement.TryGetProperty("code", out var field) && field.ValueKind == JsonValueKind.String)
                    {
                        var safeCode = field.GetString();
                        if (safeCode is not null && System.Text.RegularExpressions.Regex.IsMatch(safeCode, @"^provisioning\.[a-z_]{1,100}$"))
                            code = safeCode;
                    }
                }
                catch (JsonException) { }
                throw new DunckOps.Application.Common.Exceptions.EngineProvisioningFailureException(code, cleanupConfirmed);
            }

            var result = await response.Content.ReadFromJsonAsync<DockerEngineContainerResult>(cancellationToken: cancellationToken);
            if (result is null || string.IsNullOrWhiteSpace(result.TargetVersion))
                throw new ServiceUnavailableException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Agente não confirmou versão nativa do destino.", "Agent did not confirm the destination native version."), "docker_agent.invalid_provisioning_proof");
            if (!string.IsNullOrWhiteSpace(request.SourceConnectionString)
                && (!result.CopyCompleted || string.IsNullOrWhiteSpace(result.SourceVersion)
                    || result.CopyProof is not { TransferredBytes: > 0, Format: "native-sql-single-database-v1" }))
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                try { await CleanupEngineContainerAsync(result, request.CompanyId, cleanup.Token); }
                catch { /* Reject unproven copy even if owned-resource compensation needs reconciliation. */ }
                throw new ServiceUnavailableException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Agente não comprovou importação nativa; cópia recusada.", "Agent did not prove the native import; copy refused."), "docker_agent.invalid_copy_proof");
            }
            return result;
        }
        catch (Exception ex) when (IsDockerAgentConnectivityError(ex, cancellationToken))
        {
            _logger.LogWarning(ex, "Docker Agent is unavailable while creating engine container");
            throw DockerAgentUnavailable(ex);
        }
    }

    public async Task CleanupEngineContainerAsync(DockerEngineContainerResult result, Guid companyId, CancellationToken cancellationToken)
    {
        using var response = await _httpClient.PostAsJsonAsync("/api/engine-instances/cleanup",
            new { result.ContainerId, result.VolumeName, result.OperationId, companyId }, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new ServiceUnavailableException("Falha na compensacao do destino provisionado.", "docker_agent.provisioning_cleanup_failed");
    }

    private static async Task EnsureSuccessOrThrowAsync(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
        {
            var content = await response.Content.ReadAsStringAsync();
            if (DunckOps.Application.Common.Helpers.PostgresProvisioningErrors.CodeFromProblem(content) is { } code)
                throw new DunckOps.Domain.Exceptions.BusinessException(
                    DunckOps.Application.Common.Helpers.PostgresProvisioningErrors.Describe(code)!, code);
            throw new ServiceUnavailableException(
                $"O Docker Agent respondeu com erro ({(int)response.StatusCode}). {content}",
                "docker_agent.request_failed");
        }
    }

    private static bool IsDockerAgentConnectivityError(Exception ex, CancellationToken cancellationToken)
    {
        if (ex is HttpRequestException) return true;
        return ex is TaskCanceledException && !cancellationToken.IsCancellationRequested;
    }

    private static ServiceUnavailableException DockerAgentUnavailable(Exception ex)
    {
        return new ServiceUnavailableException(
            LocalizedText.Select("Não foi possível conectar ao Docker Agent. Verifique se o serviço docker-agent está em execução e se DOCKER_AGENT_URL está correto.", "Unable to connect to the Docker Agent. Check that the docker-agent service is running and DOCKER_AGENT_URL is correct."),
            "docker_agent.unavailable",
            ex);
    }
}

public sealed record BackupRuntimeCommandRequest(string Command, IReadOnlyDictionary<string, string> Environment);

public sealed record BackupRuntimeCommandResponse(int ExitCode, string? StdOut, string? StdErr);

public sealed record ContainerExecResult(int ExitCode, string? StdOut, string? StdErr);
