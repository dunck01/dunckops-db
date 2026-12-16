using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Exceptions;
using Microsoft.Extensions.Configuration;

namespace DunckOps.Infrastructure.Runners;

public sealed class PhysicalSnapshotRunner(
    HttpClient client,
    IConfiguration configuration,
    IServerAgentTunnelClient? tunnel = null) : IPhysicalSnapshotRunner
{
    // Opt-in only. Timeout defaults to 60 minutes; configured values must be finite (1..120).
    public bool Enabled => bool.TryParse(configuration["PHYSICAL_SNAPSHOTS_ENABLED"], out var enabled) && enabled;

    public async Task<bool> ConfirmLocalAbsenceAsync(Guid companyId, Guid snapshotId, CancellationToken cancellationToken)
    {
        if (LocalAgent() is not { } agent) return false;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(agent.Uri, $"/api/physical-snapshots/{companyId:D}/{snapshotId:D}/absence"));
        request.Headers.Add("X-Agent-Key", agent.Key);
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            return response.StatusCode == HttpStatusCode.NoContent;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return false; }
        catch (HttpRequestException) { return false; }
    }

    private (Uri Uri, string Key)? LocalAgent()
    {
        var key = configuration["DOCKER_AGENT_KEY"];
        if (string.IsNullOrWhiteSpace(key) || key.Any(char.IsControl)
            || !Uri.TryCreate(configuration["DOCKER_AGENT_URL"] ?? "http://docker-agent:8080", UriKind.Absolute, out var agent)
            || agent.Scheme is not ("http" or "https") || agent.UserInfo.Length > 0 || agent.Query.Length > 0 || agent.Fragment.Length > 0)
            return null;
        return (agent, key);
    }

    public async Task<PhysicalSnapshotResult> PrepareAsync(PhysicalSnapshotAgentRequest request, CancellationToken cancellationToken)
    {
        if (!Enabled) throw Failure("physical_snapshot.disabled");
        var minutes = 60;
        var timeout = configuration["PHYSICAL_SNAPSHOT_TIMEOUT_MINUTES"];
        if (timeout != null && (!int.TryParse(timeout, out minutes) || minutes is < 1 or > 120))
            throw Failure("physical_snapshot.configuration_invalid");

        if (request.Target != null)
        {
            if (tunnel is null) throw Failure("physical_snapshot.configuration_invalid");
            try
            {
                return await tunnel.ExecuteAsync(
                    request.Target,
                    TimeSpan.FromMinutes(minutes),
                    async (http, token) =>
                    {
                        using var msg = new HttpRequestMessage(HttpMethod.Post, "api/physical-snapshots")
                        {
                            Content = JsonContent.Create(request)
                        };
                        return await SendAndValidateAsync(http, msg, request, token);
                    },
                    cancellationToken);
            }
            catch (ForbiddenException)
            {
                throw Failure("physical_snapshot.agent_unauthorized");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw TimedOut();
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException)
            {
                throw Failure("physical_snapshot.agent_unavailable");
            }
        }

        if (LocalAgent() is not { } agent) throw Failure("physical_snapshot.configuration_invalid");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(minutes));
        using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(agent.Uri, "/api/physical-snapshots"));
        message.Headers.Add("X-Agent-Key", agent.Key);
        message.Content = JsonContent.Create(request);
        try
        {
            return await SendAndValidateAsync(client, message, request, deadline.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw TimedOut();
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            throw Failure("physical_snapshot.agent_unavailable");
        }
    }

    private static async Task<PhysicalSnapshotResult> SendAndValidateAsync(
        HttpClient http,
        HttpRequestMessage message,
        PhysicalSnapshotAgentRequest request,
        CancellationToken token)
    {
        try
        {
            using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, token);
            // Never propagate native errors, raw payloads or HTTP exceptions (including inner exceptions).
            if (response.StatusCode == HttpStatusCode.Conflict) throw Busy();
            if (response.StatusCode == HttpStatusCode.GatewayTimeout) throw TimedOut();
            using var stream = await response.Content.ReadAsStreamAsync(token);
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            int count;
            while ((count = await stream.ReadAsync(chunk, token)) != 0)
            {
                if (buffer.Length + count > 8 * 1024 * 1024) throw Failure("physical_snapshot.invalid_response");
                buffer.Write(chunk, 0, count);
            }
            using var document = JsonDocument.Parse(buffer.ToArray());
            if (!response.IsSuccessStatusCode)
            {
                var code = document.RootElement.TryGetProperty("code", out var error) && error.ValueKind == JsonValueKind.String
                    ? error.GetString() : null;
                switch (code)
                {
                    case "physical_snapshot.disabled": throw Failure(code);
                    case "physical_snapshot.image_unavailable":
                    case "physical_snapshot.runtime_failed": throw Failure(code);
                    case "physical_snapshot.busy": throw Busy();
                    case "physical_snapshot.timeout": throw TimedOut();
                    case "physical_snapshot.origin_unauthorized":
                        throw new BusinessException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Origem não autorizou o snapshot físico.", "The source did not authorize the physical snapshot."), code);
                    default: throw Failure(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                        ? "physical_snapshot.agent_unauthorized" : "physical_snapshot.failed");
                }
            }
            if (!Fields(document.RootElement, "snapshotId", "engine", "state", "scope", "relativePath", "manifestSha256", "manifest"))
                throw Failure("physical_snapshot.invalid_response");
            var result = document.RootElement.Deserialize<PhysicalSnapshotResult>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if (result == null || !Valid(result, request)) throw Failure("physical_snapshot.invalid_response");
            return result;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
        {
            throw Failure("physical_snapshot.invalid_response");
        }
    }

    private static ServiceUnavailableException Failure(string code) => new(
        code switch
        {
            "physical_snapshot.disabled" => "Snapshots fisicos desabilitados.",
            "physical_snapshot.image_unavailable" => "Imagem de snapshot fisico indisponivel.",
            _ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Não foi possível preparar o snapshot físico. Verifique a configuração e o agente.", "Unable to prepare the physical snapshot. Check the configuration and the agent.")
        }, code);

    private static ConflictException Busy() => new(
        "Ja existe um snapshot fisico em andamento para esta origem.", "physical_snapshot.busy");

    private static GatewayTimeoutException TimedOut() => new(
        "Tempo limite do snapshot fisico excedido. Verifique o estado local antes de repetir: o snapshot pode ter sido publicado sem a resposta ter sido recebida.",
        "physical_snapshot.timeout");

    private static bool Valid(PhysicalSnapshotResult result, PhysicalSnapshotAgentRequest request)
    {
        var m = result.Manifest;
        if (result.SnapshotId != request.SnapshotId || result.Engine != request.Engine
            || result.State != "prepared" || result.Scope != "instance"
            || result.RelativePath != $"physical-snapshots/{request.CompanyId:N}/{request.SnapshotId:N}" || !Hash(result.ManifestSha256)
            || !Fields(m, "schemaVersion", "snapshotId", "companyId", "engine", "scope", "state",
                "sourceContainerId", "serverVersion", "toolVersion", "runtimeImageId", "startedAt", "completedAt",
                "checkpoint", "binlog", "artifacts", "restoreValidated", "encrypted")
            || !m.GetProperty("schemaVersion").TryGetInt32(out var schemaVersion) || schemaVersion != 1
            || m.GetProperty("snapshotId").GetGuid() != request.SnapshotId
            || m.GetProperty("companyId").GetGuid() != request.CompanyId
            || m.GetProperty("engine").GetString() != request.Engine
            || m.GetProperty("state").GetString() != "prepared" || m.GetProperty("scope").GetString() != "instance"
            || m.GetProperty("restoreValidated").ValueKind != JsonValueKind.False
            || m.GetProperty("encrypted").ValueKind != JsonValueKind.False
            || !Text(m.GetProperty("sourceContainerId"), 64, "\\A[a-f0-9]{64}\\z")
            || !Text(m.GetProperty("serverVersion"), 256, "\\A[a-zA-Z0-9_.+(): /-]+\\z")
            || !Text(m.GetProperty("toolVersion"), 256, "\\A[a-zA-Z0-9_.+(): /-]+\\z")
            || !Text(m.GetProperty("runtimeImageId"), 71, "\\Asha256:[a-f0-9]{64}\\z")
            || !m.GetProperty("startedAt").TryGetDateTimeOffset(out var started)
            || !m.GetProperty("completedAt").TryGetDateTimeOffset(out var completed)
            || started.Offset != TimeSpan.Zero || completed.Offset != TimeSpan.Zero || completed < started
            || completed > DateTimeOffset.UtcNow.AddMinutes(5))
            return false;

        var checkpoint = m.GetProperty("checkpoint");
        var binlog = m.GetProperty("binlog");
        if (!Fields(checkpoint, "fromLsn", "toLsn", "lastLsn")
            || !Lsn(checkpoint.GetProperty("fromLsn"), out var fromLsn) || !Lsn(checkpoint.GetProperty("toLsn"), out var toLsn)
            || !Lsn(checkpoint.GetProperty("lastLsn"), out var lastLsn) || fromLsn != 0 || toLsn == 0 || lastLsn < toLsn
            || !Fields(binlog, "file", "position", "gtid", "gtidFormat")
            || !Text(binlog.GetProperty("file"), 256, "\\A[a-zA-Z0-9_][a-zA-Z0-9_.-]*\\.[0-9]{6,}\\z")
            || binlog.GetProperty("file").GetString()!.Contains("..", StringComparison.Ordinal)
            || !binlog.GetProperty("position").TryGetUInt64(out var position) || position < 4
            || !ValidGtid(binlog, request.Engine))
            return false;
        var artifacts = m.GetProperty("artifacts");
        if (artifacts.ValueKind != JsonValueKind.Array || artifacts.GetArrayLength() is < 1 or > 10000) return false;
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var artifact in artifacts.EnumerateArray())
        {
            if (!Fields(artifact, "path", "sizeBytes", "sha256")
                || !SafePath(artifact.GetProperty("path").GetString())
                || !paths.Add(artifact.GetProperty("path").GetString()!)
                || !artifact.GetProperty("sizeBytes").TryGetInt64(out var size) || size < 0
                || !Hash(artifact.GetProperty("sha256").GetString())) return false;
        }
        return true;
    }

    private static bool ValidGtid(JsonElement binlog, string engine)
    {
        var gtid = binlog.GetProperty("gtid");
        var format = binlog.GetProperty("gtidFormat");
        if (gtid.ValueKind == JsonValueKind.Null) return format.ValueKind == JsonValueKind.Null;
        if (format.ValueKind != JsonValueKind.String) return false;

        const string uuid = "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}";
        const string interval = "[1-9][0-9]*(?:-[1-9][0-9]*)?";
        var group = uuid + "(?::[A-Za-z_][A-Za-z0-9_]{0,31})?(?::" + interval + ")+";
        var pattern = engine == "mysql" ? "\\A" + group + "(?:," + group + ")*\\z"
            : "\\A[0-9]+-[0-9]+-[0-9]+(?:,[0-9]+-[0-9]+-[0-9]+)*\\z";
        if (format.GetString() != (engine == "mysql" ? "mysql-gtid-set" : "mariadb-gtid-position")
            || !Text(gtid, 128 * 1024, pattern)) return false;

        foreach (var entry in gtid.GetString()!.Split(','))
        {
            if (engine == "mysql")
            {
                var parts = entry.Split(':');
                var start = char.IsAsciiDigit(parts[1][0]) ? 1 : 2;
                for (var i = start; i < parts.Length; i++)
                {
                    var ends = parts[i].Split('-');
                    if (!long.TryParse(ends[0], out var from) || !long.TryParse(ends[^1], out var to) || from > to)
                        return false;
                }
            }
            else
            {
                var parts = entry.Split('-');
                if (!uint.TryParse(parts[0], out _) || !uint.TryParse(parts[1], out _) || !ulong.TryParse(parts[2], out _))
                    return false;
            }
        }
        return true;
    }

    // Exact schema rejects unexpected fields, including credentials and native diagnostic output.
    private static bool Fields(JsonElement value, params string[] names) => value.ValueKind == JsonValueKind.Object
        && value.EnumerateObject().Count() == names.Length
        && value.EnumerateObject().All(p => names.Contains(p.Name, StringComparer.Ordinal))
        && names.All(n => value.TryGetProperty(n, out _));
    private static bool Text(JsonElement value, int max, string pattern) => value.ValueKind == JsonValueKind.String
        && value.GetString() is { Length: > 0 } text && text.Length <= max
        && Regex.IsMatch(text, pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromSeconds(1));
    private static bool Lsn(JsonElement value, out ulong lsn)
    {
        lsn = 0;
        return value.ValueKind == JsonValueKind.Number ? value.TryGetUInt64(out lsn)
            : Text(value, 20, "\\A[0-9]+\\z") && ulong.TryParse(value.GetString(), out lsn);
    }
    private static bool Hash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);
    private static bool SafePath(string? value) => value is { Length: > 0 and <= 4096 }
        && !value.Any(char.IsControl) && !value.Contains('\\') && !value.Contains(':')
        && value.Split('/').All(part => part.Length > 0 && part is not ("." or ".."));
}
