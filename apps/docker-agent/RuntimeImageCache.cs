using Docker.DotNet;
using Docker.DotNet.Models;
using System.Text.RegularExpressions;

// Only operator-configured, versioned distribution images may be downloaded.
// Caller-supplied container metadata never authorizes an arbitrary image pull.
internal static class RuntimeImageCache
{
    private static readonly SemaphoreSlim PullGate = new(1, 1);

    internal static async Task<ImageInspectResponse> EnsureAsync(IDockerClient docker,
        IConfiguration configuration, string image, CancellationToken ct)
    {
        try { return await docker.Images.InspectImageAsync(image, ct); }
        catch (DockerImageNotFoundException) { }

        var policy = configuration["ENGINE_PROVISIONING_ALLOW_IMAGE_PULL"]?.Trim();
        var permitted = string.IsNullOrEmpty(policy) || string.Equals(policy, "true", StringComparison.OrdinalIgnoreCase);
        var published = Regex.IsMatch(image,
            @"\Aghcr\.io/[a-z0-9_-]+/dunckops-(?:(?:backup|engine-artifacts|mysql-snapshot|mariadb-snapshot|mysql-operations|mariadb-operations|mongo-operations|cassandra-operations)-runtime:[0-9]+\.[0-9]+\.[0-9]+|engine-copy-runtime:(?:mysql-8\.[04]|mariadb-(?:10\.11|11\.4))-[0-9]+\.[0-9]+\.[0-9]+)\z");
        var official = Regex.IsMatch(image, @"\A(?:postgres:1[4-8](?:\.[0-9]+)?|mysql:8\.(?:0|4)(?:\.[0-9]+)?|mariadb:(?:10\.11|11\.4)(?:\.[0-9]+)?|mongo:(?:[678]\.0|8\.2)(?:\.[0-9]+)?|cassandra:5\.0(?:\.[0-9]+)?)\z");
        if (!permitted || !(published || official))
            return await docker.Images.InspectImageAsync(image, ct); // Preserve missing-image handling and offline/custom policy.

        await PullGate.WaitAsync(ct);
        try
        {
            try { return await docker.Images.InspectImageAsync(image, ct); }
            catch (DockerImageNotFoundException) { }
            Console.WriteLine($"[runtime-image] Downloading required image {image}");
            string? failure = null;
            var progress = new PullProgress(message =>
            {
                if (!string.IsNullOrEmpty(message.ErrorMessage)) failure = "runtime_image.download_failed";
            });
            await docker.Images.CreateImageAsync(new ImagesCreateParameters { FromImage = image }, null, progress, ct);
            if (failure != null) throw new InvalidOperationException(failure);
            return await docker.Images.InspectImageAsync(image, ct);
        }
        finally { PullGate.Release(); }
    }

    // Progress<T> dispatches asynchronously; consume daemon errors before returning.
    private sealed class PullProgress(Action<JSONMessage> report) : IProgress<JSONMessage>
    {
        public void Report(JSONMessage value) => report(value);
    }

    internal static async Task PrepareEngineAsync(IDockerClient docker, IConfiguration cfg, string engine, CancellationToken ct)
    {
        var keys = new List<string>();
        var multi = bool.TryParse(cfg["MULTI_ENGINE_OPERATIONS_ENABLED"], out var enabled) && enabled;
        var physical = bool.TryParse(cfg["PHYSICAL_SNAPSHOTS_ENABLED"], out var snapshots) && snapshots;
        if (multi)
        {
            keys.Add("ENGINE_ARTIFACTS_RUNTIME_IMAGE");
            var key = engine switch
            {
                "mysql" => "MYSQL_OPERATIONS_RUNTIME_IMAGE",
                "mariadb" => "MARIADB_OPERATIONS_RUNTIME_IMAGE",
                "mongodb" => "MONGO_OPERATIONS_RUNTIME_IMAGE",
                "cassandra" => "CASSANDRA_OPERATIONS_RUNTIME_IMAGE",
                _ => null
            };
            if (key != null) keys.Add(key);
        }
        if (physical && engine is "mysql" or "mariadb") keys.Add(engine.ToUpperInvariant() + "_SNAPSHOT_RUNTIME_IMAGE");
        foreach (var key in keys)
            if (!string.IsNullOrWhiteSpace(cfg[key])) await EnsureAsync(docker, cfg, cfg[key]!, ct);
    }
}
