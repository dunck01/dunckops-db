using System.Text.Json;
using System.Text.RegularExpressions;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using Microsoft.Extensions.Configuration;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Infrastructure.Services;

public sealed class EngineRegistrationAgent(
    HttpClient client,
    IConfiguration configuration,
    IServerAgentTunnelClient? tunnel = null) : IEngineRegistrationAgent
{
    private async Task<JsonElement> GetLegacyAsync(string path, CancellationToken ct)
    {
        var key = configuration["DOCKER_AGENT_KEY"];
        if (string.IsNullOrWhiteSpace(key) || key.Any(char.IsControl) ||
            !Uri.TryCreate(configuration["DOCKER_AGENT_URL"] ?? "http://docker-agent:8080", UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
            throw new InvalidOperationException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Configuração do agente inválida.", "Invalid agent configuration."));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(uri, path));
        request.Headers.Add("X-Agent-Key", key);
        return await SendAndParseAsync(client, request, deadline.Token);
    }

    private Task<JsonElement> GetScopedAsync(ServerAgentExecutionTarget target, string path, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (tunnel is null)
            throw new InvalidOperationException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Transporte de túnel do agente remoto não configurado.", "Remote agent tunnel transport not configured."));
        var relative = path.TrimStart('/');
        return tunnel.ExecuteAsync(target, TimeSpan.FromSeconds(30), async (http, token) =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, relative);
            return await SendAndParseAsync(http, request, token);
        }, ct);
    }

    private static async Task<JsonElement> SendAndParseAsync(HttpClient http, HttpRequestMessage request, CancellationToken ct)
    {
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
        {
            // A stopped managed source is transient: callers wait for it instead of treating it as a definitive refusal.
            if (response.StatusCode == System.Net.HttpStatusCode.Conflict &&
                (await response.Content.ReadAsStringAsync(ct)).Contains("\"engine_registration.source_not_running\"", StringComparison.Ordinal))
                throw new ForbiddenException(LocalizedText.Select("O container do banco não está em execução.", "The database container is not running."), "engine_source.not_running");
            throw new ForbiddenException("Agente recusou registro da fonte.", "engine_source.agent_rejected");
        }
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var bytes = new byte[8193];
        var length = 0;
        int count;
        while (length < bytes.Length && (count = await stream.ReadAsync(bytes.AsMemory(length), ct)) > 0) length += count;
        if (length > 8192) throw new InvalidOperationException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Resposta do agente inválida.", "Invalid agent response."));
        using var doc = JsonDocument.Parse(bytes.AsMemory(0, length), new JsonDocumentOptions { MaxDepth = 8 });
        if (doc.RootElement.ValueKind != JsonValueKind.Object || doc.RootElement.EnumerateObject().GroupBy(p => p.Name).Any(g => g.Count() != 1))
            throw new InvalidOperationException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Resposta do agente inválida.", "Invalid agent response."));
        return doc.RootElement.Clone();
    }

    private static string Text(JsonElement response, string name, int max)
    {
        if (!response.TryGetProperty(name, out var field) || field.ValueKind != JsonValueKind.String || field.GetString() is not { } value ||
            value.Length > max || value.Any(char.IsControl)) throw new InvalidOperationException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Resposta do agente inválida.", "Invalid agent response."));
        return value;
    }

    public async Task<EngineRegistrationHost> GetHostAsync(CancellationToken ct)
        => ParseHost(await GetLegacyAsync("/api/engine-registration/host", ct));

    public async Task<EngineRegistrationHost> GetHostAsync(ServerAgentExecutionTarget target, CancellationToken ct)
        => ParseHost(await GetScopedAsync(target, "/api/engine-registration/host", ct));

    private static EngineRegistrationHost ParseHost(JsonElement result)
    {
        var id = Text(result, "agentId", 256);
        if (string.IsNullOrWhiteSpace(id) || result.EnumerateObject().Count() != 2) throw new InvalidOperationException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Resposta do agente inválida.", "Invalid agent response."));
        return new(id, Text(result, "name", 256));
    }

    public async Task<EngineContainerPresence> GetContainerPresenceAsync(Guid companyId, string containerId, CancellationToken ct)
    {
        ValidatePresenceInput(companyId, containerId);
        return ParsePresence(await GetLegacyAsync($"/api/engine-registration/presence?companyId={companyId:D}&containerId={containerId}", ct), companyId, containerId);
    }

    public async Task<EngineContainerPresence> GetContainerPresenceAsync(ServerAgentExecutionTarget target, string containerId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        ValidatePresenceInput(target.CompanyId, containerId);
        return ParsePresence(await GetScopedAsync(target, $"/api/engine-registration/presence?companyId={target.CompanyId:D}&containerId={containerId}", ct), target.CompanyId, containerId);
    }

    private static void ValidatePresenceInput(Guid companyId, string containerId)
    {
        if (companyId == Guid.Empty || !Regex.IsMatch(containerId, "\\A[a-f0-9]{64}\\z")) throw new ArgumentException("Container identity invalid.");
    }

    private static EngineContainerPresence ParsePresence(JsonElement result, Guid companyId, string containerId)
    {
        if (result.EnumerateObject().Count() != 4 || Text(result, "containerId", 64) != containerId ||
            !result.TryGetProperty("companyId", out var company) || !company.TryGetGuid(out var owner) || owner != companyId ||
            !result.TryGetProperty("present", out var present) || present.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidOperationException("Container presence proof invalid.");
        var agentId = Text(result, "agentId", 256);
        if (string.IsNullOrWhiteSpace(agentId)) throw new InvalidOperationException("Container host proof invalid.");
        return new(agentId, owner, containerId, present.GetBoolean());
    }

    public async Task<EngineRegistrationInspection> InspectAsync(Guid companyId, string containerId, string engine, string scope, string databaseName,
        CancellationToken ct, string purpose = "source")
    {
        var path = BuildInspectPath(companyId, containerId, engine, scope, databaseName, purpose);
        return ParseInspection(await GetLegacyAsync(path, ct), containerId, engine, scope, databaseName);
    }

    public async Task<EngineRegistrationInspection> InspectAsync(ServerAgentExecutionTarget target, string containerId, string engine, string scope, string databaseName,
        CancellationToken ct, string purpose = "source")
    {
        ArgumentNullException.ThrowIfNull(target);
        var path = BuildInspectPath(target.CompanyId, containerId, engine, scope, databaseName, purpose);
        return ParseInspection(await GetScopedAsync(target, path, ct), containerId, engine, scope, databaseName);
    }

    private static string BuildInspectPath(Guid companyId, string containerId, string engine, string scope, string databaseName, string purpose)
    {
        if (purpose is not ("source" or "restore-target") ||
            (purpose == "restore-target" && engine is not ("mysql" or "mariadb")))
            throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Finalidade de inspeção inválida.", "Invalid inspection purpose."));
        if (string.IsNullOrWhiteSpace(containerId) || containerId.Length > 256 || containerId.Any(char.IsControl)) throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Container inválido.", "Invalid container."));
        return $"/api/engine-registration/inspect?companyId={companyId:D}&containerId={Uri.EscapeDataString(containerId)}&engine={Uri.EscapeDataString(engine)}&scope={Uri.EscapeDataString(scope)}&databaseName={Uri.EscapeDataString(databaseName)}&purpose={Uri.EscapeDataString(purpose)}";
    }

    private static EngineRegistrationInspection ParseInspection(JsonElement result, string containerId, string engine, string scope, string databaseName)
    {
        var id = Text(result, "containerId", 64);
        var host = Text(result, "agentId", 256);
        if (!Regex.IsMatch(id, "\\A[a-f0-9]{64}\\z") || Regex.IsMatch(containerId, "\\A[a-f0-9]{64}\\z") && id != containerId ||
            string.IsNullOrWhiteSpace(host) || Text(result, "engine", 32) != engine ||
            Text(result, "scope", 32) != scope || Text(result, "databaseName", 128) != databaseName || result.EnumerateObject().Count() != 5)
            throw new InvalidOperationException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Resposta do agente inválida.", "Invalid agent response."));
        return new(host, id, engine, scope, databaseName);
    }
}
