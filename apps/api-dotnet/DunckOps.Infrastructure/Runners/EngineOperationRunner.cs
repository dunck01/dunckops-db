using DunckOps.Application.Common.Helpers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using Microsoft.Extensions.Configuration;

namespace DunckOps.Infrastructure.Runners;

public sealed class EngineOperationRunner(
    HttpClient client,
    IConfiguration configuration,
    IServerAgentTunnelClient? tunnel = null) : IEngineOperationRunner
{
    public bool Enabled => bool.TryParse(configuration["MULTI_ENGINE_OPERATIONS_ENABLED"], out var value) && value;

    public async Task<EngineOperationResponse> ExecuteAsync(string engine, string operation, EngineOperationAgentRequest request, CancellationToken ct)
    {
        EngineOperationResponse Error(int status, string code) => new(status,
            new(request.OperationId, engine, operation, status == 501 ? "unsupported" : status == 503 ? "disabled" : "rejected",
                JsonSerializer.SerializeToElement(new { code })));
        if (!EngineOperationRegistry.Known(engine, operation)) return Error(400, "engine_operation.invalid_operation");
        if (!EngineOperationRegistry.ValidParameters(engine, operation, request.Parameters)) return Error(400, "engine_operation.invalid_parameters");
        if (!Enabled && !EngineOperationRegistry.IsActorControl(engine, operation, request.Parameters)) return Error(503, "multi_engine_operations_disabled");
        var minutes = 60;
        var timeout = configuration["DOCKER_AGENT_TIMEOUT_MINUTES"];
        if (timeout != null && (!int.TryParse(timeout, out minutes) || minutes < 1))
            return Error(503, "engine_operation.configuration_invalid");
        // Existing agent settings may allow 720 minutes; this transport never exceeds 120.
        minutes = Math.Min(minutes, 120);

        if (request.Target != null)
        {
            if (tunnel is null)
                return Error(503, "engine_operation.configuration_invalid");
            try
            {
                return await tunnel.ExecuteAsync(
                    request.Target,
                    TimeSpan.FromMinutes(minutes),
                    async (http, token) =>
                    {
                        using var msg = new HttpRequestMessage(HttpMethod.Post, $"api/engine-operations/{engine}/{operation}")
                        {
                            Content = JsonContent.Create(request)
                        };
                        return await SendAndValidateAsync(http, msg, engine, operation, request, Error, token);
                    },
                    ct);
            }
            catch (ForbiddenException)
            {
                return Error(403, "engine_operation.source_unauthorized");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return Error(504, "engine_operation.timeout_completion_unknown");
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException)
            {
                return Error(502, "engine_operation.agent_unavailable");
            }
        }

        var key = configuration["DOCKER_AGENT_KEY"];
        if (string.IsNullOrWhiteSpace(key) || key.Any(char.IsControl) ||
            !Uri.TryCreate(configuration["DOCKER_AGENT_URL"] ?? "http://docker-agent:8080", UriKind.Absolute, out var agent) ||
            agent.Scheme is not ("http" or "https") || agent.UserInfo.Length != 0 || agent.Query.Length != 0 || agent.Fragment.Length != 0)
            return Error(503, "engine_operation.configuration_invalid");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMinutes(minutes));
        using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(agent, $"/api/engine-operations/{engine}/{operation}"));
        message.Headers.Add("X-Agent-Key", key);
        message.Content = JsonContent.Create(request);
        try
        {
            return await SendAndValidateAsync(client, message, engine, operation, request, Error, deadline.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Error(504, "engine_operation.timeout_completion_unknown");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            return Error(502, "engine_operation.agent_unavailable");
        }
    }

    public async Task<bool> ConfirmMongoSnapshotAbsenceAsync(Guid companyId, Guid snapshotId, CancellationToken cancellationToken)
    {
        if (companyId == Guid.Empty || snapshotId == Guid.Empty) return false;
        var key = configuration["DOCKER_AGENT_KEY"];
        if (string.IsNullOrWhiteSpace(key) || key.Any(char.IsControl) ||
            !Uri.TryCreate(configuration["DOCKER_AGENT_URL"] ?? "http://docker-agent:8080", UriKind.Absolute, out var agent) ||
            agent.Scheme is not ("http" or "https") || agent.UserInfo.Length != 0 || agent.Query.Length != 0 || agent.Fragment.Length != 0)
            return false;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var request = new HttpRequestMessage(HttpMethod.Get,
            new Uri(agent, $"/api/engine-operations/mongodb/snapshots/{companyId:D}/{snapshotId:D}/absence"));
        request.Headers.Add("X-Agent-Key", key);
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            return response.StatusCode == System.Net.HttpStatusCode.NoContent;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            return false;
        }
    }

    public async Task<string?> CheckCassandraRestoreMemoryAsync(ServerAgentExecutionTarget? target, CancellationToken cancellationToken)
    {
        static async Task<string?> ReadResponseAsync(HttpResponseMessage response, CancellationToken ct)
        {
            if (response.StatusCode == System.Net.HttpStatusCode.NoContent) return null;
            if ((int)response.StatusCode == 422)
            {
                try
                {
                    using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                    if (doc.RootElement.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String)
                        return c.GetString();
                }
                catch { }
                return "cassandra_insufficient_memory";
            }
            return null;
        }

        if (target != null)
        {
            if (tunnel is null) return null;
            try
            {
                return await tunnel.ExecuteAsync(target, TimeSpan.FromSeconds(15), async (http, token) =>
                {
                    using var msg = new HttpRequestMessage(HttpMethod.Get, "api/engine-operations/cassandra/restore-admission");
                    using var resp = await http.SendAsync(msg, HttpCompletionOption.ResponseContentRead, token);
                    return await ReadResponseAsync(resp, token);
                }, cancellationToken);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
            {
                return null;
            }
        }

        var key = configuration["DOCKER_AGENT_KEY"];
        if (string.IsNullOrWhiteSpace(key) || key.Any(char.IsControl) ||
            !Uri.TryCreate(configuration["DOCKER_AGENT_URL"] ?? "http://docker-agent:8080", UriKind.Absolute, out var agent) ||
            agent.Scheme is not ("http" or "https") || agent.UserInfo.Length != 0 || agent.Query.Length != 0 || agent.Fragment.Length != 0)
            return null;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(agent, "/api/engine-operations/cassandra/restore-admission"));
        request.Headers.Add("X-Agent-Key", key);
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token);
            return await ReadResponseAsync(response, timeout.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            return null;
        }
    }

    private static async Task<EngineOperationResponse> SendAndValidateAsync(
        HttpClient http,
        HttpRequestMessage message,
        string engine,
        string operation,
        EngineOperationAgentRequest request,
        Func<int, string, EngineOperationResponse> Error,
        CancellationToken token)
    {
        try
        {
            // No retries: a lost response may follow a completed operation or topology change.
            using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, token);
            if (response.Content.Headers.ContentLength > 8 * 1024 * 1024)
                return Error(502, "engine_operation.invalid_response");
            using var stream = await response.Content.ReadAsStreamAsync(token);
            using var body = new MemoryStream();
            var chunk = new byte[8192];
            int count;
            while ((count = await stream.ReadAsync(chunk, token)) != 0)
            {
                if (body.Length + count > 8 * 1024 * 1024) return Error(502, "engine_operation.invalid_response");
                body.Write(chunk, 0, count);
            }
            using var doc = JsonDocument.Parse(body.GetBuffer().AsMemory(0, (int)body.Length), new JsonDocumentOptions { MaxDepth = 32 });
            var root = doc.RootElement;
            var status = (int)response.StatusCode;
            if (!Shape(root, "operationId:identity engine:text operation:text state:text details:object") ||
                root.GetProperty("engine").GetString() != engine || root.GetProperty("operation").GetString() != operation)
                return Error(502, "engine_operation.invalid_response");
            var receivedId = root.GetProperty("operationId").GetGuid();
            // Modules can reject before parsing their envelope. Only fixed preflight errors
            // may have an empty UUID; no agent identity/details are passed through for them.
            if (receivedId == Guid.Empty && status is 400 or 503)
                return status == 400 ? Error(400, "engine_operation.invalid_parameters") : Error(503, "engine_operation.agent_unavailable");
            if (receivedId != request.OperationId) return Error(502, "engine_operation.invalid_response");
            if (!response.IsSuccessStatusCode && engine == "cassandra" && status == 422 &&
                root.GetProperty("details").TryGetProperty("code", out var cassandraCode) &&
                cassandraCode.ValueKind == JsonValueKind.String && CassandraOperationErrors.Known(cassandraCode.GetString()))
                return Error(422, cassandraCode.GetString()!);
            // Stopping a binlog collector that had already failed: the agent removed it; definitive, not uncertain.
            if (!response.IsSuccessStatusCode && engine is "mysql" or "mariadb" or "mongodb" && operation == "stop-log-collection" && status == 422 &&
                root.GetProperty("details").TryGetProperty("code", out var stopCode) && stopCode.ValueKind == JsonValueKind.String &&
                stopCode.GetString() == "collector_failed_stopped")
                return Error(422, "collector_failed_stopped");
            if (!response.IsSuccessStatusCode && operation == "restore-into" && engine != "cassandra" && status is 403 or 409 or 422 &&
                root.GetProperty("details").TryGetProperty("code", out var restoreCode) && restoreCode.ValueKind == JsonValueKind.String &&
                EngineRestoreErrors.Map(restoreCode.GetString()) is { } mappedRestore)
                return Error(422, mappedRestore);
            if (!response.IsSuccessStatusCode)
                return status switch
                {
                    400 => Error(400, "engine_operation.invalid_parameters"),
                    403 => Error(403, "engine_operation.source_unauthorized"),
                    404 => Error(404, "engine_operation.resource_not_found"),
                    409 => Error(409, "engine_operation.busy"),
                    422 => Error(422, "engine_operation.validation_failed"),
                    501 => Error(501, "operation_not_implemented"),
                    503 => Error(503, "engine_operation.agent_unavailable"),
                    504 => Error(504, "engine_operation.timeout_completion_unknown"),
                    _ => Error(502, "engine_operation.agent_failed")
                };
            var state = root.GetProperty("state").GetString()!;
            var details = root.GetProperty("details");
            if (!ValidDetails(engine, operation, state, details, request))
                return Error(502, "engine_operation.invalid_response");
            return new(status, new(request.OperationId, engine, operation, state, details.Clone()));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or KeyNotFoundException or OverflowException)
        {
            return Error(502, "engine_operation.invalid_response");
        }
    }

    private static bool ValidDetails(string engine, string operation, string state, JsonElement d, EngineOperationAgentRequest request)
    {
        if (!EngineOperationRegistry.Implemented(engine).Contains(operation, StringComparer.Ordinal)) return false;
        if (engine == "cassandra") return ValidCassandra(operation, state, d, request);
        if (engine is "mysql" or "mariadb" or "mongodb" && operation == "collection-status")
            return state is "collecting" or "stopped" or "failed" &&
                Shape(d, engine == "mongodb"
                    ? "collectionId:uuid snapshotId:uuid batches:number snapshotCompletedAtUtc:date coverageEndUtc:date? code:text?"
                    : "collectionId:uuid snapshotId:uuid sealedFiles:number snapshotCompletedAtUtc:date coverageEndUtc:date? code:text?") &&
                InputId(request.Parameters, "collectionId", d.GetProperty("collectionId")) && InputId(request.Parameters, "snapshotId", d.GetProperty("snapshotId"));
        if (engine is "mysql" or "mariadb" or "mongodb" && operation == "restore-into")
            return state == "completed" &&
                Shape(d, "schemaVersion:number operationId:uuid snapshotId:uuid manifestSha256:hash sourceDatabase:name targetDatabase:name targetBoundary:text collectionId:uuid? targetTimeUtc:date? restoredDataset:object targetDataset:object validatedAtUtc:date") &&
                d.GetProperty("schemaVersion").GetInt64() == 1 && d.GetProperty("operationId").GetGuid() == request.OperationId &&
                InputId(request.Parameters, "snapshotId", d.GetProperty("snapshotId")) &&
                request.Parameters.TryGetProperty(engine == "mongodb" ? "targetDatabase" : "destinationDatabase", out var into) &&
                into.GetString() == d.GetProperty("targetDatabase").GetString() &&
                d.GetProperty("targetBoundary").GetString() == (d.GetProperty("collectionId").ValueKind == JsonValueKind.Null ? "snapshot" : "exclusive-instant") &&
                d.GetProperty("restoredDataset").ValueKind == JsonValueKind.Object &&
                d.GetProperty("restoredDataset").GetRawText() == d.GetProperty("targetDataset").GetRawText();
        if (engine is "mysql" or "mariadb")
        {
            if (operation is "start-log-collection" or "stop-log-collection" or "promote-standby")
                return ValidMySqlManaged(engine, operation, state, d, request);
            if (state != (operation == "configure-standby" ? "standby" : "validated") || !Shape(d, "snapshotId:uuid scope:text manifestSha256:hash validationReport:path targetRetained:bool targetContainerId:container? targetVolume:name? networkMode:name readOnly:bool validation:object pitr:object? standby:object?")) return false;
            var v = d.GetProperty("validation");
            return Shape(v, "schemaVersion:number companyId:uuid operationId:uuid snapshotId:uuid engine:text scope:text manifestSha256:hash checkpoint:object binlog:object validatedAtUtc:date targetContainerId:container targetVolume:name runtimeImageId:image serverImageId:image serverVersion:text authenticatedConnectivity:bool tlsEncrypted:bool readOnly:bool applicationTableCount:number dataIntegrityCertified:bool") &&
                Shape(v.GetProperty("checkpoint"), "fromLsn:digits toLsn:digits lastLsn:digits") &&
                Shape(v.GetProperty("binlog"), "file:name position:number gtid:gtid? gtidFormat:text?") &&
                v.GetProperty("companyId").GetGuid() == request.CompanyId && v.GetProperty("operationId").GetGuid() == request.OperationId &&
                v.GetProperty("snapshotId").GetGuid() == d.GetProperty("snapshotId").GetGuid() &&
                InputId(request.Parameters, "snapshotId", d.GetProperty("snapshotId")) && v.GetProperty("engine").GetString() == engine &&
                d.GetProperty("manifestSha256").GetString() == v.GetProperty("manifestSha256").GetString() &&
                d.GetProperty("validationReport").GetString() == $"mysql-operations/{request.CompanyId:N}/{request.OperationId:N}/validation.json" &&
                v.GetProperty("schemaVersion").GetInt64() == 1 &&
                ValidTarget(d, v, operation, request.Parameters) &&
                d.GetProperty("scope").GetString() == "instance" && v.GetProperty("scope").GetString() == "instance" &&
                (operation == "configure-standby" ? Scalar(d.GetProperty("networkMode"), "container") : d.GetProperty("networkMode").GetString() == "none") &&
                ValidMySqlProofs(engine, operation, d, request) && d.GetProperty("readOnly").GetBoolean() &&
                v.GetProperty("authenticatedConnectivity").GetBoolean() && v.GetProperty("tlsEncrypted").GetBoolean() && v.GetProperty("readOnly").GetBoolean() &&
                (v.GetProperty("dataIntegrityCertified").ValueKind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False);
        }
        return operation switch
        {
            "snapshot" => state == "completed" && Shape(d, "snapshotId:uuid lastClusterTime:object manifestSha256:hash format:text") &&
                d.GetProperty("snapshotId").GetGuid() == request.OperationId && Cluster(d.GetProperty("lastClusterTime")) &&
                d.GetProperty("format").GetString() == "mongodump-directory-with-oplog",
            "start-log-collection" => state == "running" && Shape(d, "collectionId:uuid lastClusterTime:object") &&
                d.GetProperty("collectionId").GetGuid() == request.OperationId && Cluster(d.GetProperty("lastClusterTime")),
            "stop-log-collection" => state == "stopped" && Shape(d, "collectionId:uuid coverageVerified:bool") &&
                InputId(request.Parameters, "collectionId", d.GetProperty("collectionId")) && !d.GetProperty("coverageVerified").GetBoolean(),
            "verify-restore" or "restore-pitr" => state == "completed" &&
                Shape(d, "schemaVersion:number operationId:uuid snapshotId:uuid snapshotManifestSha256:hash targetClusterTime:object targetBoundary:text lastAppliedClusterTime:object validatedAtUtc:date isolated:bool targetRetained:bool baseDataset:object restoredDataset:object nativeRestoreSucceeded:bool") &&
                d.GetProperty("schemaVersion").GetInt64() == 1 && d.GetProperty("operationId").GetGuid() == request.OperationId && InputId(request.Parameters, "snapshotId", d.GetProperty("snapshotId")) &&
                ValidMongoBoundary(operation, d, request.Parameters) && Dataset(d.GetProperty("baseDataset")) && Dataset(d.GetProperty("restoredDataset")) &&
                (operation != "verify-restore" || MatchingDataset(d.GetProperty("baseDataset"), d.GetProperty("restoredDataset"))) &&
                d.GetProperty("isolated").GetBoolean() && !d.GetProperty("targetRetained").GetBoolean() && d.GetProperty("nativeRestoreSucceeded").GetBoolean(),
            "configure-standby" => state == "completed" && Shape(d, "operationId:uuid secondaryDelaySecs:number hidden:bool priority:number votes:number configVersion:number configCommitted:bool secondaryVerified:bool originalConfigSha256:hash verifiedAtUtc:date") &&
                d.GetProperty("operationId").GetGuid() == request.OperationId &&
                request.Parameters.TryGetProperty("secondaryDelaySecs", out var delay) && delay.TryGetInt32(out var seconds) &&
                seconds is >= 0 and <= 86400 && d.GetProperty("secondaryDelaySecs").GetInt64() == seconds && d.GetProperty("hidden").GetBoolean() &&
                d.GetProperty("priority").GetInt64() == 0 && d.GetProperty("votes").GetInt64() == 0 &&
                d.GetProperty("configCommitted").GetBoolean() && d.GetProperty("secondaryVerified").GetBoolean(),
            _ => false
        };
    }

    private static bool ValidCassandra(string operation, string state, JsonElement d, EngineOperationAgentRequest request) => operation switch
    {
        "snapshot" when state == "waiting-for-schema" => Shape(d, "code:text") &&
            d.GetProperty("code").GetString() == "cassandra_waiting_for_schema",
        "snapshot" => state == "completed" && Shape(d, "snapshotId:uuid keyspace:name tableCount:number manifestSha256:hash format:text startedAtUtc:date") &&
            d.GetProperty("snapshotId").GetGuid() == request.OperationId && d.GetProperty("tableCount").GetInt64() > 0 &&
            d.GetProperty("format").GetString() == "cassandra-keyspace-snapshot" &&
            request.Parameters.TryGetProperty("keyspace", out var keyspace) && keyspace.GetString() == d.GetProperty("keyspace").GetString(),
        "start-log-collection" => state == "running" && Shape(d, "collectionId:uuid floorSegmentId:digits") &&
            d.GetProperty("collectionId").GetGuid() == request.OperationId,
        "stop-log-collection" or "collection-status" => (state is "stopped" or "failed" || operation == "collection-status" && state == "running") &&
            (operation == "stop-log-collection"
                ? Shape(d, "collectionId:uuid coverageVerified:bool coverageEndUtc:date? code:text?")
                // Status also carries the chain identity so readers can bind it to the cataloged base snapshot.
                : Shape(d, "collectionId:uuid snapshotId:uuid snapshotManifestSha256:hash sourceContainerId:text keyspace:name sealedSegmentCount:number coverageVerified:bool coverageEndUtc:date? code:text?")) &&
            InputId(request.Parameters, "collectionId", d.GetProperty("collectionId")) && !d.GetProperty("coverageVerified").GetBoolean() &&
            (state == "failed" ? CassandraOperationErrors.Known(d.GetProperty("code").GetString()) : d.GetProperty("code").ValueKind == JsonValueKind.Null),
        "restore-pitr" => state == "completed" &&
            Shape(d, "schemaVersion:number operationId:uuid snapshotId:uuid snapshotManifestSha256:hash keyspace:name targetBoundary:text validatedAtUtc:date isolated:bool targetRetained:bool baseDataset:object restoredDataset:object nativeRestoreSucceeded:bool collectionId:uuid targetTimeUtc:date coverageEndUtc:date segmentsReplayed:number") &&
            d.GetProperty("schemaVersion").GetInt64() == 1 && d.GetProperty("operationId").GetGuid() == request.OperationId &&
            InputId(request.Parameters, "snapshotId", d.GetProperty("snapshotId")) && InputId(request.Parameters, "collectionId", d.GetProperty("collectionId")) &&
            d.GetProperty("targetBoundary").GetString() == "inclusive-instant" &&
            request.Parameters.TryGetProperty("targetTimeUtc", out var requested) && requested.GetString() == d.GetProperty("targetTimeUtc").GetString() &&
            d.GetProperty("targetTimeUtc").GetDateTimeOffset() <= d.GetProperty("coverageEndUtc").GetDateTimeOffset() &&
            d.GetProperty("segmentsReplayed").GetInt64() > 0 &&
            CassandraDataset(d.GetProperty("baseDataset")) && CassandraDataset(d.GetProperty("restoredDataset")) &&
            d.GetProperty("isolated").GetBoolean() && !d.GetProperty("targetRetained").GetBoolean() && d.GetProperty("nativeRestoreSucceeded").GetBoolean(),
        "restore-into" => state == "completed" &&
            Shape(d, "schemaVersion:number operationId:uuid snapshotId:uuid snapshotManifestSha256:hash keyspace:name targetKeyspace:name targetBoundary:text validatedAtUtc:date restoredDataset:object targetDataset:object collectionId:uuid? targetTimeUtc:date? segmentsReplayed:number") &&
            d.GetProperty("schemaVersion").GetInt64() == 1 && d.GetProperty("operationId").GetGuid() == request.OperationId &&
            InputId(request.Parameters, "snapshotId", d.GetProperty("snapshotId")) &&
            request.Parameters.TryGetProperty("keyspace", out var destination) && destination.GetString() == d.GetProperty("targetKeyspace").GetString() &&
            CassandraDataset(d.GetProperty("restoredDataset")) && CassandraDataset(d.GetProperty("targetDataset")) &&
            d.GetProperty("restoredDataset").GetRawText() == d.GetProperty("targetDataset").GetRawText(),
        "verify-restore" => state == "completed" &&
            Shape(d, "schemaVersion:number operationId:uuid snapshotId:uuid snapshotManifestSha256:hash keyspace:name targetBoundary:text validatedAtUtc:date isolated:bool targetRetained:bool baseDataset:object restoredDataset:object nativeRestoreSucceeded:bool") &&
            d.GetProperty("schemaVersion").GetInt64() == 1 && d.GetProperty("operationId").GetGuid() == request.OperationId &&
            InputId(request.Parameters, "snapshotId", d.GetProperty("snapshotId")) && d.GetProperty("targetBoundary").GetString() == "inclusive-base" &&
            CassandraDataset(d.GetProperty("baseDataset")) && CassandraDataset(d.GetProperty("restoredDataset")) &&
            d.GetProperty("baseDataset").GetRawText() == d.GetProperty("restoredDataset").GetRawText() &&
            d.GetProperty("isolated").GetBoolean() && !d.GetProperty("targetRetained").GetBoolean() && d.GetProperty("nativeRestoreSucceeded").GetBoolean(),
        _ => false
    };

    private static bool CassandraDataset(JsonElement v) => Shape(v, "tables:number rows:number sha256:hash") && v.GetProperty("tables").GetInt64() > 0;

    private static bool ValidMongoBoundary(string operation, JsonElement details, JsonElement parameters)
    {
        var target = details.GetProperty("targetClusterTime");
        var applied = details.GetProperty("lastAppliedClusterTime");
        if (!Cluster(target) || !Cluster(applied)) return false;
        // BSON Timestamp order is unsigned seconds, then unsigned increment, not wall-clock alone.
        static ulong Ordinal(JsonElement value) => ((ulong)value.GetProperty("seconds").GetUInt32() << 32) |
            value.GetProperty("increment").GetUInt32();
        var boundary = details.GetProperty("targetBoundary").GetString();
        if (operation == "verify-restore") return boundary == "inclusive-base" && Ordinal(applied) == Ordinal(target);
        if (boundary != "exclusive" || Ordinal(applied) >= Ordinal(target)) return false;
        if (parameters.TryGetProperty("targetClusterTime", out var requested) && requested.ValueKind != JsonValueKind.Null)
            return Cluster(requested) && Ordinal(requested) == Ordinal(target);
        if (!parameters.TryGetProperty("targetTimeUtc", out var utc) || utc.ValueKind != JsonValueKind.String ||
            utc.GetString() is not { } text || !Match(text, "[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z") ||
            !DateTimeOffset.TryParseExact(text, "yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out var date)) return false;
        var seconds = date.ToUnixTimeSeconds();
        return seconds is >= 0 and <= uint.MaxValue && target.GetProperty("seconds").GetUInt32() == (uint)seconds &&
            target.GetProperty("increment").GetUInt32() == 0;
    }

    private static bool MySqlIdentity(JsonElement d, string engine, EngineOperationAgentRequest request) =>
        d.GetProperty("companyId").GetGuid() == request.CompanyId && d.GetProperty("operationId").GetGuid() == request.OperationId &&
        d.GetProperty("engine").GetString() == engine;

    private static bool ValidMySqlManaged(string engine, string operation, string state, JsonElement d, EngineOperationAgentRequest request)
    {
        if (operation == "start-log-collection")
            return state == "collecting" && Shape(d, "collectionId:uuid collectorContainerId:container snapshotId:uuid manifestSha256:hash continuous:bool") &&
                d.GetProperty("collectionId").GetGuid() == request.OperationId && InputId(request.Parameters, "snapshotId", d.GetProperty("snapshotId")) && d.GetProperty("continuous").GetBoolean();
        if (operation == "stop-log-collection")
            return state == "stopped" && Shape(d, "collectionId:uuid snapshotId:uuid state:text headSha256:hash sealedFiles:number credentialsRemoved:bool activeLogExcluded:bool") &&
                InputId(request.Parameters, "collectionId", d.GetProperty("collectionId")) && d.GetProperty("state").GetString() == "stopped" &&
                d.GetProperty("credentialsRemoved").GetBoolean() && d.GetProperty("activeLogExcluded").GetBoolean();
        return state == "promoted" && Shape(d, "state:text readOnly:bool replicationDetached:bool dataLossRisk:bool catchUpRequested:bool sourceFenced:bool sourceUnmodified:bool sourceContainerId:container companyId:uuid operationId:uuid snapshotId:uuid manifestSha256:hash targetContainerId:container engine:text completedAtUtc:date") &&
            MySqlIdentity(d, engine, request) && d.GetProperty("state").GetString() == "promoted" && !d.GetProperty("readOnly").GetBoolean() &&
            d.GetProperty("replicationDetached").GetBoolean() && !d.GetProperty("sourceFenced").GetBoolean() && d.GetProperty("sourceUnmodified").GetBoolean() &&
            request.Parameters.GetProperty("catchUp").GetBoolean() == d.GetProperty("catchUpRequested").GetBoolean() &&
            (!d.GetProperty("dataLossRisk").GetBoolean() || request.Parameters.GetProperty("allowDataLoss").GetBoolean());
    }

    private static bool ValidMySqlProofs(string engine, string operation, JsonElement d, EngineOperationAgentRequest request)
    {
        var p = d.GetProperty("pitr");
        var s = d.GetProperty("standby");
        if (operation == "restore-pitr")
        {
            if (!Shape(p, "collectionId:uuid manifestSha256:hash planHeadSha256:hash planSequence:number targetTimeUtc:date coveredThroughUtc:date cutoffSemantics:text transactionCount:number files:array snapshotId:uuid companyId:uuid operationId:uuid engine:text state:text completedAtUtc:date sourceUnmodified:bool") ||
                !MySqlIdentity(p, engine, request) || !InputId(request.Parameters, "collectionId", p.GetProperty("collectionId")) ||
                p.GetProperty("snapshotId").GetGuid() != d.GetProperty("snapshotId").GetGuid() || p.GetProperty("manifestSha256").GetString() != d.GetProperty("manifestSha256").GetString() ||
                p.GetProperty("targetTimeUtc").GetString() != request.Parameters.GetProperty("targetTimeUtc").GetString() ||
                p.GetProperty("cutoffSemantics").GetString() != "commit-before-exclusive-utc" || p.GetProperty("state").GetString() != "replayed" || !p.GetProperty("sourceUnmodified").GetBoolean() ||
                p.GetProperty("files").GetArrayLength() > 10000 || !p.GetProperty("files").EnumerateArray().All(f => Shape(f, "file:name startPosition:number stopPosition:number") && f.GetProperty("stopPosition").GetInt64() > f.GetProperty("startPosition").GetInt64())) return false;
        }
        else if (p.ValueKind != JsonValueKind.Null) return false;
        if (operation != "configure-standby") return s.ValueKind == JsonValueKind.Null;
        return Shape(s, "state:text actualDelaySeconds:number ioRunning:bool sqlRunning:bool readOnly:bool tlsRequired:bool secondsBehindSource:lag? remainingDelaySeconds:lag? sourceContainerId:container companyId:uuid operationId:uuid snapshotId:uuid manifestSha256:hash targetContainerId:container engine:text completedAtUtc:date") &&
            MySqlIdentity(s, engine, request) && s.GetProperty("snapshotId").GetGuid() == d.GetProperty("snapshotId").GetGuid() &&
            s.GetProperty("manifestSha256").GetString() == d.GetProperty("manifestSha256").GetString() && s.GetProperty("targetContainerId").GetString() == d.GetProperty("targetContainerId").GetString() &&
            s.GetProperty("state").GetString() == "standby" && s.GetProperty("actualDelaySeconds").GetInt64() == request.Parameters.GetProperty("delaySeconds").GetInt64() &&
            s.GetProperty("ioRunning").GetBoolean() && s.GetProperty("sqlRunning").GetBoolean() && s.GetProperty("readOnly").GetBoolean() && s.GetProperty("tlsRequired").GetBoolean();
    }

    private static bool ValidTarget(JsonElement details, JsonElement validation, string operation, JsonElement parameters)
    {
        var keep = operation == "configure-standby" || operation is "restore" or "restore-pitr" && parameters.TryGetProperty("keepTarget", out var requested) && requested.ValueKind == JsonValueKind.True;
        if (details.GetProperty("targetRetained").GetBoolean() != keep) return false;
        return keep
            ? details.GetProperty("targetContainerId").GetString() == validation.GetProperty("targetContainerId").GetString() &&
                details.GetProperty("targetVolume").GetString() == validation.GetProperty("targetVolume").GetString()
            : details.GetProperty("targetContainerId").ValueKind == JsonValueKind.Null && details.GetProperty("targetVolume").ValueKind == JsonValueKind.Null;
    }

    private static bool InputId(JsonElement input, string name, JsonElement value) =>
        input.TryGetProperty(name, out var id) && id.ValueKind == JsonValueKind.String && id.TryGetGuid(out var parsed) && parsed == value.GetGuid();
    private static bool Cluster(JsonElement v) => Shape(v, "seconds:number increment:number") &&
        v.GetProperty("seconds").TryGetUInt32(out _) && v.GetProperty("increment").TryGetUInt32(out _);
    private static bool Dataset(JsonElement v) => Shape(v, "collections:number documents:number sha256:hash");
    private static bool MatchingDataset(JsonElement baseline, JsonElement restored) =>
        baseline.GetProperty("collections").GetInt64() == restored.GetProperty("collections").GetInt64() &&
        baseline.GetProperty("documents").GetInt64() == restored.GetProperty("documents").GetInt64() &&
        string.Equals(baseline.GetProperty("sha256").GetString(), restored.GetProperty("sha256").GetString(), StringComparison.Ordinal);

    // Exact per-module response schemas: no credentials, native diagnostics or extra public fields.
    private static bool Shape(JsonElement value, string schema)
    {
        if (value.ValueKind != JsonValueKind.Object) return false;
        var fields = schema.Split(' ').Select(s => s.Split(':')).ToArray();
        return value.EnumerateObject().Count() == fields.Length &&
            value.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() == fields.Length &&
            fields.All(f => value.TryGetProperty(f[0], out var v) && Scalar(v, f[1]));
    }

    private static bool Scalar(JsonElement value, string kind)
    {
        if (kind.EndsWith('?'))
        {
            if (value.ValueKind == JsonValueKind.Null) return true;
            kind = kind[..^1];
        }
        if (kind == "object") return value.ValueKind == JsonValueKind.Object;
        if (kind == "array") return value.ValueKind == JsonValueKind.Array;
        if (kind == "bool") return value.ValueKind is JsonValueKind.True or JsonValueKind.False;
        if (kind == "number") return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var n) && n >= 0;
        if (kind == "digits" && value.ValueKind == JsonValueKind.Number) return value.TryGetUInt64(out _);
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 } text ||
            text.Length > (kind == "gtid" ? 128 * 1024 : 4096) || text.Any(char.IsControl)) return false;
        return kind switch
        {
            "uuid" => Guid.TryParseExact(text, "D", out var id) && id != Guid.Empty && id.ToString("D") == text,
            "identity" => Guid.TryParseExact(text, "D", out var identity) && identity.ToString("D") == text,
            "hash" => Match(text, "[a-f0-9]{64}"),
            "container" => Match(text, "[a-f0-9]{64}"),
            "image" => Match(text, "sha256:[a-f0-9]{64}"),
            "name" => Match(text, "[a-zA-Z0-9][a-zA-Z0-9_.-]{0,254}"),
            "path" => !text.Contains('\\') && !text.Contains(':') && text.Split('/').All(p => p.Length > 0 && p is not ("." or "..")) && Match(text, "[a-zA-Z0-9_./-]+"),
            "date" => DateTimeOffset.TryParse(text, out var date) && date.Offset == TimeSpan.Zero,
            "digits" => ulong.TryParse(text, out _),
            "lag" => text == "NULL" || ulong.TryParse(text, out _),
            "gtid" => Match(text, "[a-zA-Z0-9_:,.-]+"),
            "text" => text.Length <= 256 && Match(text, "[a-zA-Z0-9_.+(): /-]+"),
            _ => false
        };
    }
    private static bool Match(string value, string pattern) => Regex.IsMatch(value, "\\A" + pattern + "\\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromSeconds(1));
}
