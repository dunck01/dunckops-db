using System.Text.Json;
using System.Text.Json.Serialization;

namespace DunckOps.Application.Interfaces;

public sealed record EngineOperationResult(Guid OperationId, string Engine, string Operation, string State, JsonElement Details);
public sealed record EngineOperationResponse(int StatusCode, EngineOperationResult Result);
public sealed record EngineOperationAgentRequest(Guid CompanyId, Guid OperationId, JsonElement Parameters)
{
    [JsonIgnore]
    public ServerAgentExecutionTarget? Target { get; init; }
    public override string ToString() => nameof(EngineOperationAgentRequest);
}
public sealed record EngineOperationCapability(string Engine, string Label, string[] ImplementedOperations,
    bool Experimental, bool Enabled, bool Ready, string? Reason, bool PhysicalSnapshotsEnabled,
    bool PitrEnabled, bool DelayedStandbyEnabled);
public sealed record EngineOperationSource(string Id, string Name, string Image, string Engine);

public interface IEngineOperationRunner
{
    bool Enabled { get; }
    Task<EngineOperationResponse> ExecuteAsync(string engine, string operation, EngineOperationAgentRequest request, CancellationToken cancellationToken);
    Task<bool> ConfirmMongoSnapshotAbsenceAsync(Guid companyId, Guid snapshotId, CancellationToken cancellationToken) => Task.FromResult(false);
    Task<string?> CheckCassandraRestoreMemoryAsync(ServerAgentExecutionTarget? target, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
}

// Static implementation registry, not image discovery or a claim of global engine support.
public static class EngineOperationRegistry
{
    public static IReadOnlyList<string> Engines { get; } = Array.AsReadOnly(new[] { "mysql", "mariadb", "mongodb", "cassandra" });
    // Engines whose containers can be registered as managed sources.
    public static IReadOnlyList<string> SourceEngines { get; } = Array.AsReadOnly(new[] { "mysql", "mariadb", "mongodb", "cassandra" });
    public static string[] Implemented(string engine) => engine switch
    {
        "mysql" or "mariadb" => ["verify-restore", "restore", "start-log-collection", "stop-log-collection", "restore-pitr", "configure-standby", "promote-standby", "collection-status", "restore-into"],
        "mongodb" => ["snapshot", "start-log-collection", "stop-log-collection", "verify-restore", "restore-pitr", "configure-standby", "collection-status", "restore-into"],
        "cassandra" => ["snapshot", "start-log-collection", "stop-log-collection", "verify-restore", "restore-pitr", "collection-status", "restore-into"],
        _ => []
    };
    public static bool Known(string engine, string operation) => engine switch
    {
        "mysql" or "mariadb" => Implemented(engine).Contains(operation, StringComparer.Ordinal),
        "mongodb" or "cassandra" => Implemented(engine).Contains(operation, StringComparer.Ordinal),
        _ => false
    };

    public static bool ValidParameters(string engine, string operation, JsonElement p)
    {
        if (!Known(engine, operation) || p.ValueKind != JsonValueKind.Object) return false;
        var action = p.TryGetProperty("action", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : null;
        var fields = (engine, operation) switch
        {
            ("mysql" or "mariadb", "verify-restore") => "snapshotId username password",
            ("mysql" or "mariadb", "restore") => "snapshotId username password keepTarget",
            ("mysql" or "mariadb", "start-log-collection") => "snapshotId sourceContainer username password",
            ("mysql" or "mariadb", "stop-log-collection") => "collectionId",
            ("mysql" or "mariadb", "restore-pitr") => "snapshotId collectionId targetTimeUtc username password keepTarget",
            ("mysql" or "mariadb", "configure-standby") => "snapshotId sourceContainer username password replicationUser replicationPassword delaySeconds allowSourceNetworkAttachment",
            ("mysql" or "mariadb", "promote-standby") => "targetContainer username password catchUp allowDataLoss",
            ("mysql" or "mariadb" or "mongodb", "collection-status") => "collectionId snapshotId",
            // Source credentials read the isolated restored copy; destination = a new empty managed database.
            ("mysql" or "mariadb", "restore-into") => "snapshotId username password destinationContainer destinationUsername destinationPassword sourceDatabase destinationDatabase",
            ("mongodb", "restore-into") => "sourceContainer replicaSet username password snapshotId sourceDatabase targetDatabase",
            ("mongodb", "snapshot") => "sourceContainer replicaSet username password",
            ("mongodb", "start-log-collection") => "sourceContainer replicaSet username password snapshotId",
            ("mongodb", "stop-log-collection") => "collectionId",
            ("mongodb", "verify-restore") => "snapshotId",
            ("mongodb", "configure-standby") => "sourceContainer replicaSet username password targetContainer targetMemberHost secondaryDelaySecs allowReplicaSetReconfigure",
            ("mongodb", "restore-pitr") => "snapshotId collectionId",
            ("cassandra", "snapshot") => "sourceContainer keyspace username password",
            ("cassandra", "start-log-collection") => "sourceContainer keyspace username password snapshotId",
            ("cassandra", "stop-log-collection" or "collection-status") => "collectionId",
            ("cassandra", "verify-restore") => "snapshotId",
            ("cassandra", "restore-pitr") => "snapshotId collectionId targetTimeUtc",
            // Destination = a new empty managed database (sourceContainer/keyspace/credentials of the destination).
            ("cassandra", "restore-into") => "sourceContainer keyspace username password snapshotId",
            _ => ""
        };
        if (fields.Length == 0) return false;
        var required = fields.Split(' ');
        var allowed = required.ToHashSet(StringComparer.Ordinal);
        if (operation == "restore-into")
        {
            allowed.Add("collectionId");
            allowed.Add("targetTimeUtc");
            var chain = p.TryGetProperty("collectionId", out var collection) && collection.ValueKind != JsonValueKind.Null;
            var instant = p.TryGetProperty("targetTimeUtc", out var at) && at.ValueKind != JsonValueKind.Null;
            if (chain != instant) return false;
            if (!chain) return required.All(f => p.TryGetProperty(f, out _)) &&
                p.EnumerateObject().All(f => allowed.Contains(f.Name) && (f.Value.ValueKind == JsonValueKind.Null && f.Name is "collectionId" or "targetTimeUtc" || Parameter(f.Name, f.Value, engine)));
        }
        if (engine == "mongodb" && operation == "restore-pitr")
        {
            allowed.Add("targetTimeUtc");
            allowed.Add("targetClusterTime");
            var time = p.TryGetProperty("targetTimeUtc", out var t) && t.ValueKind != JsonValueKind.Null;
            var cluster = p.TryGetProperty("targetClusterTime", out var c) && c.ValueKind != JsonValueKind.Null;
            if (time == cluster) return false;
        }
        var names = new HashSet<string>(StringComparer.Ordinal);
        return required.All(f => p.TryGetProperty(f, out _)) && p.EnumerateObject().All(f =>
            names.Add(f.Name) && allowed.Contains(f.Name) && Parameter(f.Name, f.Value, engine));
    }

    public static bool IsActorControl(string engine, string operation, JsonElement parameters) =>
        ValidParameters(engine, operation, parameters) &&
        engine is "mysql" or "mariadb" or "mongodb" or "cassandra" && operation == "stop-log-collection";

    private static bool Parameter(string name, JsonElement value, string engine)
    {
        if (name is "sourceDatabase" or "destinationDatabase" or "targetDatabase")
            return value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 and <= 64 } db && System.Text.RegularExpressions.Regex.IsMatch(db, "\\A[a-zA-Z0-9_$-]+\\z");
        if (name == "destinationPassword") return value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 and <= 4096 } pw && !pw.Any(char.IsControl);
        if (name == "expectedManifestSha256") return value.ValueKind == JsonValueKind.String && value.GetString() is { Length: 64 } sha && System.Text.RegularExpressions.Regex.IsMatch(sha, "\\A[a-f0-9]{64}\\z");
        if (name is "targetTimeUtc" or "targetClusterTime" && engine == "mongodb" && value.ValueKind == JsonValueKind.Null) return true;
        if (name == "targetClusterTime")
            return value.ValueKind == JsonValueKind.Object && value.EnumerateObject().Count() == 2 &&
                value.TryGetProperty("seconds", out var seconds) && seconds.ValueKind == JsonValueKind.Number && seconds.TryGetUInt32(out _) &&
                value.TryGetProperty("increment", out var increment) && increment.ValueKind == JsonValueKind.Number && increment.TryGetUInt32(out _);
        if (name.EndsWith("Id", StringComparison.Ordinal)) return value.ValueKind == JsonValueKind.String && value.TryGetGuid(out var id) && id != Guid.Empty;
        if (name is "keepTarget" or "catchUp" or "allowDataLoss") return value.ValueKind is JsonValueKind.True or JsonValueKind.False;
        if (name.StartsWith("consent", StringComparison.Ordinal) || name is "allowSourceNetworkAttachment" or "allowReplicaSetReconfigure") return value.ValueKind == JsonValueKind.True;
        if (name is "delaySeconds" or "secondaryDelaySecs" or "intervalSeconds") return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) && n >= 0;
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 } text || text.Any(char.IsControl)) return false;
        return text.Length <= (name is "password" or "replicationPassword" ? 4096 : 256);
    }
}
