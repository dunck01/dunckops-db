using System.Text.Json;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.ControlPlane;

public sealed record DiscoveredServerContainerDto(
    string Id,
    string Name,
    string Image,
    string Engine,
    string State);

public sealed record DiscoverServerContainersResult(
    Guid ServerId,
    Guid BindingId,
    Guid AgentInstanceId,
    string HostDaemonId,
    string HostName,
    IReadOnlyList<DiscoveredServerContainerDto> Containers);

public sealed record DiscoverServerContainersQuery(
    Guid CompanyId,
    Guid UserId,
    Guid ServerId) : IRequest<DiscoverServerContainersResult>;

public sealed class DiscoverServerContainersQueryHandler(
    IServerAgentDbContext agents,
    IAuthorizationService authorization,
    IServerAgentTunnelClient tunnel) : IRequestHandler<DiscoverServerContainersQuery, DiscoverServerContainersResult>
{
    public async Task<DiscoverServerContainersResult> Handle(DiscoverServerContainersQuery request, CancellationToken cancellationToken)
    {
        if (request.CompanyId == Guid.Empty || request.UserId == Guid.Empty || request.ServerId == Guid.Empty)
            throw new ForbiddenException();

        if (!await authorization.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
            throw new ForbiddenException(
                LocalizedText.Select("Apenas administradores podem inspecionar servidores.", "Only administrators can inspect servers."),
                "server.admin_required");

        var binding = await agents.ServerAgentBindings.AsNoTracking()
            .SingleOrDefaultAsync(x => x.CompanyId == request.CompanyId && x.ServerId == request.ServerId &&
                x.IsActive && x.State == "active", cancellationToken)
            ?? throw new ForbiddenException(
                LocalizedText.Select("O servidor exige um vínculo de agente ativo.", "The server requires an active agent binding."),
                "server_agent.binding_not_active");

        var target = new ServerAgentExecutionTarget(
            request.CompanyId,
            request.ServerId,
            binding.Id,
            binding.AgentInstanceId,
            binding.Revision);

        return await tunnel.ExecuteAsync(target, TimeSpan.FromSeconds(30), async (http, ct) =>
        {
            var hostJson = await ReadJsonAsync(http, "api/engine-registration/host", 8192, ct);
            if (hostJson.ValueKind != JsonValueKind.Object || hostJson.EnumerateObject().Count() != 2 ||
                !hostJson.TryGetProperty("agentId", out var agentIdProp) || agentIdProp.ValueKind != JsonValueKind.String ||
                agentIdProp.GetString() is not { Length: > 0 and <= 256 } daemonId || daemonId.Any(char.IsControl) ||
                !hostJson.TryGetProperty("name", out var nameProp) || nameProp.ValueKind != JsonValueKind.String ||
                nameProp.GetString() is not { Length: > 0 and <= 256 } hostName || hostName.Any(char.IsControl))
                throw new InvalidOperationException("server_agent.invalid_host_response");

            var containersJson = await ReadJsonAsync(http, "api/containers", 65536, ct);
            if (containersJson.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("server_agent.invalid_containers_response");

            var discovered = new List<DiscoveredServerContainerDto>();
            var tenantText = request.CompanyId.ToString("D");
            foreach (var item in containersJson.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    !item.TryGetProperty("labels", out var labels) || labels.ValueKind != JsonValueKind.Object ||
                    !labels.TryGetProperty("pitr.managed", out var managed) || managed.ValueKind != JsonValueKind.String ||
                    managed.GetString() != "true" ||
                    !labels.TryGetProperty("pitr.company-id", out var owner) || owner.ValueKind != JsonValueKind.String ||
                    owner.GetString() != tenantText)
                    continue;

                var id = item.TryGetProperty("id", out var idProp) && idProp.ValueKind == JsonValueKind.String ? idProp.GetString() ?? "" : "";
                var name = item.TryGetProperty("name", out var nProp) && nProp.ValueKind == JsonValueKind.String ? nProp.GetString() ?? "" : "";
                var image = item.TryGetProperty("image", out var imgProp) && imgProp.ValueKind == JsonValueKind.String ? imgProp.GetString() ?? "" : "";
                var state = item.TryGetProperty("state", out var stProp) && stProp.ValueKind == JsonValueKind.String ? stProp.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(id) || id.Length > 128 || id.Any(char.IsControl) ||
                    string.IsNullOrWhiteSpace(name) || name.Length > 256 || name.Any(char.IsControl) ||
                    image.Length > 512 || image.Any(char.IsControl) || state.Length > 64 || state.Any(char.IsControl))
                    continue;

                var engine = labels.TryGetProperty("pitr.engine", out var engProp) && engProp.ValueKind == JsonValueKind.String
                    ? engProp.GetString() ?? "unknown"
                    : DetectEngineFromImage(image);
                discovered.Add(new DiscoveredServerContainerDto(id, name, image, engine, state));
            }

            return new DiscoverServerContainersResult(
                request.ServerId,
                binding.Id,
                binding.AgentInstanceId,
                daemonId,
                hostName,
                discovered);
        }, cancellationToken);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpClient http, string path, int maxBytes, CancellationToken ct)
    {
        using var response = await http.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new ForbiddenException(
                LocalizedText.Select("Agente remoto recusou a inspeção.", "Remote agent rejected inspection."),
                "server_agent.inspection_rejected");

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var bytes = new byte[maxBytes + 1];
        var length = 0;
        int read;
        while (length < bytes.Length && (read = await stream.ReadAsync(bytes.AsMemory(length), ct)) > 0)
            length += read;
        if (length > maxBytes)
            throw new InvalidOperationException("server_agent.response_too_large");

        using var doc = JsonDocument.Parse(bytes.AsMemory(0, length), new JsonDocumentOptions { MaxDepth = 8 });
        return doc.RootElement.Clone();
    }

    private static string DetectEngineFromImage(string image)
    {
        var baseImage = image.Split('@')[0].Split(':')[0];
        return baseImage switch
        {
            "mysql" or "docker.io/library/mysql" => "mysql",
            "mariadb" or "docker.io/library/mariadb" => "mariadb",
            "mongo" or "docker.io/library/mongo" => "mongodb",
            "cassandra" or "docker.io/library/cassandra" => "cassandra",
            "postgres" or "docker.io/library/postgres" => "postgresql",
            _ => "unknown"
        };
    }
}
