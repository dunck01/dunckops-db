using System.Net.Http.Json;
using System.Text.Json;
using DunckOps.Application.Interfaces;
using Microsoft.Extensions.Configuration;

namespace DunckOps.Infrastructure.Services;

public sealed class EngineProvisioningCapabilities(HttpClient client, IConfiguration configuration)
    : IEngineProvisioningCapabilities
{
    public async Task<IReadOnlyDictionary<string, EngineProvisioningCapability>> GetAsync(Guid companyId, CancellationToken cancellationToken)
    {
        if (!string.Equals(configuration["MULTI_ENGINE_OPERATIONS_ENABLED"], "true", StringComparison.OrdinalIgnoreCase))
            return new Dictionary<string, EngineProvisioningCapability>
            {
                ["mysql"] = new([], Reason: "multi_engine_disabled"), ["mariadb"] = new([], Reason: "multi_engine_disabled"),
                ["mongodb"] = new([], Reason: "multi_engine_disabled"),
                ["cassandra"] = new([], Reason: "multi_engine_disabled")
            };
        var key = configuration["DOCKER_AGENT_KEY"];
        if (string.IsNullOrWhiteSpace(key) || key.Any(char.IsControl) ||
            !Uri.TryCreate(configuration["DOCKER_AGENT_URL"] ?? "http://docker-agent:8080", UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
            throw new InvalidOperationException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Configuração do agente inválida.", "Invalid agent configuration."));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(uri, $"/api/engine-instances/capabilities?companyId={companyId:D}"));
        request.Headers.Add("X-Agent-Key", key);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(8192, deadline.Token);
        var result = await response.Content.ReadFromJsonAsync<Dictionary<string, EngineProvisioningCapability>>(cancellationToken: deadline.Token)
            ?? throw new JsonException("Capacidades ausentes.");
        foreach (var capability in result.Values)
        {
            if (capability is null || capability.Versions is { Length: > 32 } ||
                capability.Versions?.Any(v => string.IsNullOrWhiteSpace(v) || v.Length > 64 || v.Any(char.IsControl)) == true
                || capability.CopyVersions is { Length: > 32 }
                || capability.CopyVersions?.Any(v => string.IsNullOrWhiteSpace(v) || v.Length > 64 || v.Any(char.IsControl)) == true
                 || capability.CopyScope is { Length: > 128 } || capability.Reason is { Length: > 512 }
                 || capability.MissingImages is { Length: > 16 }
                 || capability.MissingImages?.Any(i => string.IsNullOrWhiteSpace(i) || i.Length > 200 || i.Any(char.IsControl)) == true)
                throw new JsonException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Capacidades inválidas.", "Invalid capabilities."));
        }
        return result;
    }
}
