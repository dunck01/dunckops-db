using System.Text.RegularExpressions;

// A dedicated remote agent is launched over SSH with only its identity settings (AGENT_BINDING_ID, DUNCKOPS_VERSION).
// It gets the same native engine surface as a local install: engine flags on, runtime images of its own
// release from the official registry (same allowlist and tag policy as RuntimeImageCache) and a private engine network.
// shortcut: runtime images are pulled by release tag like local installs; pin them by signed digest when the release envelope carries runtime digests.
internal static class RemoteAgentDefaults
{
    internal const string EngineNetwork = "dunckops-engines";

    internal static bool IsRemote(IConfiguration cfg) =>
        Guid.TryParse(cfg["AGENT_BINDING_ID"], out var binding) && binding != Guid.Empty;

    internal static void Apply(IConfiguration cfg)
    {
        if (!IsRemote(cfg)) return;
        var version = cfg["DUNCKOPS_VERSION"]?.Trim();
        if (version is null || !Regex.IsMatch(version, @"\A[0-9]+\.[0-9]+\.[0-9]+\z")) return;
        // Forks publish under their own GHCR owner, baked into the agent image (build arg REGISTRY_OWNER).
        var owner = cfg["DUNCKOPS_REGISTRY_OWNER"]?.Trim();
        var registry = "ghcr.io/" + (owner is not null && Regex.IsMatch(owner, @"\A[a-z0-9][a-z0-9-]{0,38}\z") ? owner : "dunck01");
        var defaults = new Dictionary<string, string>
        {
            ["MULTI_ENGINE_OPERATIONS_ENABLED"] = "true",
            ["PHYSICAL_SNAPSHOTS_ENABLED"] = "true",
            ["ENGINE_PROVISIONING_NETWORK"] = EngineNetwork,
            ["ENGINE_PROVISIONING_BIND_ADDRESS"] = "127.0.0.1",
            ["ENGINE_ARTIFACTS_RUNTIME_IMAGE"] = $"{registry}/dunckops-engine-artifacts-runtime:{version}",
            ["MYSQL_OPERATIONS_RUNTIME_IMAGE"] = $"{registry}/dunckops-mysql-operations-runtime:{version}",
            ["MARIADB_OPERATIONS_RUNTIME_IMAGE"] = $"{registry}/dunckops-mariadb-operations-runtime:{version}",
            ["MONGO_OPERATIONS_RUNTIME_IMAGE"] = $"{registry}/dunckops-mongo-operations-runtime:{version}",
            ["CASSANDRA_OPERATIONS_RUNTIME_IMAGE"] = $"{registry}/dunckops-cassandra-operations-runtime:{version}",
            ["MYSQL_SNAPSHOT_RUNTIME_IMAGE"] = $"{registry}/dunckops-mysql-snapshot-runtime:{version}",
            ["MARIADB_SNAPSHOT_RUNTIME_IMAGE"] = $"{registry}/dunckops-mariadb-snapshot-runtime:{version}",
            ["ENGINE_COPY_RUNTIME_IMAGE_PREFIX"] = $"{registry}/dunckops-engine-copy-runtime",
            ["ENGINE_COPY_RUNTIME_VERSION"] = version,
        };
        // Explicit operator settings always win.
        foreach (var (key, value) in defaults)
            if (string.IsNullOrWhiteSpace(cfg[key])) cfg[key] = value;
    }
}
