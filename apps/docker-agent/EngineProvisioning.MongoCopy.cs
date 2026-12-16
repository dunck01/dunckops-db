using Docker.DotNet;
using Docker.DotNet.Models;
using MongoDB.Bson;
using MongoDB.Driver;
using System.Text.Json;
using System.Text.RegularExpressions;

internal static partial class EngineProvisioning
{
    private sealed class MongoCopySource : IAsyncDisposable
    {
        public required MongoClient Client { get; init; }
        public required MongoUrl SourceUrl { get; init; }
        public required string Host { get; init; }
        public required int Port { get; init; }
        public required string DatabaseName { get; init; }
        public required string Username { get; init; }
        public required string Password { get; init; }
        public required string AuthSource { get; init; }
        public required bool UseTls { get; init; }
        public required string Version { get; init; }
        public required string Family { get; init; }
        public required string[] Collections { get; init; }
        public required string ClientImage { get; init; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static MongoUrl ParseMongoSource(string connectionString)
    {
        if (!connectionString.StartsWith("mongodb://", StringComparison.OrdinalIgnoreCase)
            && !connectionString.StartsWith("mongodb+srv://", StringComparison.OrdinalIgnoreCase))
            throw new ProvisioningFailure("invalid_source_connection");

        MongoUrl url;
        try { url = new MongoUrl(connectionString); }
        catch { throw new ProvisioningFailure("invalid_source_connection"); }

        if (string.IsNullOrWhiteSpace(url.DatabaseName)
            || !Regex.IsMatch(url.DatabaseName, @"^[a-zA-Z0-9_][a-zA-Z0-9_-]{0,63}$")
            || url.DatabaseName is "admin" or "config" or "local")
            throw new ProvisioningFailure("invalid_source_database");

        return url;
    }

    private static async Task<MongoCopySource> PreflightMongoCopyAsync(string connectionString,
        IDockerClient docker, IConfiguration configuration, Dictionary<string, string> labels, string network, CancellationToken ct)
    {
        var url = ParseMongoSource(connectionString);
        var settings = MongoClientSettings.FromUrl(url);
        settings.ServerSelectionTimeout = TimeSpan.FromSeconds(5);
        settings.ConnectTimeout = TimeSpan.FromSeconds(5);
        var client = new MongoClient(settings);

        try
        {
            await client.GetDatabase(url.DatabaseName).RunCommandAsync<BsonDocument>(new BsonDocument("ping", 1), cancellationToken: ct);
        }
        catch (Exception)
        {
            throw new ProvisioningFailure("source_database_not_authenticated");
        }

        string version = "7.0.0";
        try
        {
            var buildInfo = await client.GetDatabase("admin").RunCommandAsync<BsonDocument>(new BsonDocument("buildInfo", 1), cancellationToken: ct);
            if (buildInfo.Contains("version"))
                version = buildInfo["version"].AsString;
        }
        catch { }

        var match = Regex.Match(version, @"^([678]\.0|8\.2)");
        var family = match.Success ? match.Groups[1].Value : "7.0";

        var collections = new List<string>();
        using (var cursor = await client.GetDatabase(url.DatabaseName).ListCollectionNamesAsync(cancellationToken: ct))
        {
            while (await cursor.MoveNextAsync(ct))
            {
                foreach (var coll in cursor.Current)
                {
                    if (coll.StartsWith("system.", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!Regex.IsMatch(coll, @"^[a-zA-Z0-9_][a-zA-Z0-9_$-]{0,63}$") || collections.Count >= 4096)
                        throw new ProvisioningFailure("unsupported_collection_identifier_or_count");
                    collections.Add(coll);
                }
            }
        }

        var clientImage = $"mongo:{family}";
        try
        {
            await docker.Images.InspectImageAsync(clientImage, ct);
        }
        catch (DockerImageNotFoundException)
        {
            if (!AllowImagePull(configuration))
                throw new ProvisioningFailure("copy_runtime_image_missing");
            await docker.Images.CreateImageAsync(new ImagesCreateParameters { FromImage = clientImage }, null, new Progress<JSONMessage>(), ct);
        }

        return new MongoCopySource
        {
            Client = client,
            SourceUrl = url,
            Host = url.Server?.Host ?? "127.0.0.1",
            Port = url.Server?.Port ?? 27017,
            DatabaseName = url.DatabaseName,
            Username = url.Username ?? "",
            Password = url.Password ?? "",
            AuthSource = url.AuthenticationSource ?? "admin",
            UseTls = url.UseTls,
            Version = version,
            Family = family,
            Collections = collections.ToArray(),
            ClientImage = clientImage
        };
    }

    private static async Task<CopyProof> ImportMongoCopyAsync(MongoCopySource source,
        string targetHost, int targetPort, string runtimeHost, CreateEngineInstanceRequest request,
        IDockerClient docker, Dictionary<string, string> labels, string network, CancellationToken ct)
    {
        var sourceHost = source.Host is "localhost" or "127.0.0.1" or "::1"
            ? "host.docker.internal" : source.Host;

        var sourceCred = !string.IsNullOrEmpty(source.Username)
            ? $"{Uri.EscapeDataString(source.Username)}:{Uri.EscapeDataString(source.Password)}@" : "";
        var sourceAuth = !string.IsNullOrEmpty(source.AuthSource) ? $"?authSource={Uri.EscapeDataString(source.AuthSource)}" : "";
        if (source.UseTls) sourceAuth += (sourceAuth.Contains('?') ? "&" : "?") + "tls=true";
        var sourceUri = $"mongodb://{sourceCred}{sourceHost}:{source.Port}/{source.DatabaseName}{sourceAuth}";

        var targetCred = !string.IsNullOrEmpty(request.Username)
            ? $"{Uri.EscapeDataString(request.Username)}:{Uri.EscapeDataString(request.Password ?? "")}@" : "";
        var targetUri = $"mongodb://{targetCred}{runtimeHost}:27017/{request.DatabaseName}?authSource=admin";

        var containerName = $"dunckops-mongo-copy-{Guid.NewGuid():N}";
        var command = "set -eu; umask 077; trap 'rm -f /tmp/mongo.archive /tmp/dump.err /tmp/restore.err' EXIT; " +
            "export_ver=$(mongodump --version 2>&1 | head -n1); " +
            "import_ver=$(mongorestore --version 2>&1 | head -n1); " +
            "mongodump --uri=\"$SOURCE_URI\" --archive=/tmp/mongo.archive 2> /tmp/dump.err || { cat /tmp/dump.err >&2; exit 21; }; " +
            "mongorestore --uri=\"$TARGET_URI\" --archive=/tmp/mongo.archive --drop --nsInclude=\"$SOURCE_DB.*\" --nsFrom=\"$SOURCE_DB.*\" --nsTo=\"$TARGET_DB.*\" 2> /tmp/restore.err || { cat /tmp/restore.err >&2; exit 22; }; " +
            "sha256=$(sha256sum /tmp/mongo.archive | cut -d' ' -f1); " +
            "size=$(wc -c < /tmp/mongo.archive | tr -d ' '); " +
            "echo \"{\\\"dumpSha256\\\":\\\"$sha256\\\",\\\"transferredBytes\\\":$size,\\\"exportToolVersion\\\":\\\"$export_ver\\\",\\\"importToolVersion\\\":\\\"$import_ver\\\"}\"";

        var created = await docker.Containers.CreateContainerAsync(new CreateContainerParameters
        {
            Name = containerName,
            Image = source.ClientImage,
            Entrypoint = ["/bin/sh"],
            Cmd = ["-c", command],
            Env = new List<string>
            {
                $"SOURCE_URI={sourceUri}",
                $"TARGET_URI={targetUri}",
                $"SOURCE_DB={source.DatabaseName}",
                $"TARGET_DB={request.DatabaseName}"
            },
            Labels = new Dictionary<string, string>(labels) { ["pitr.role"] = "mongo-copy-client" },
            HostConfig = new HostConfig
            {
                NetworkMode = network,
                AutoRemove = false,
                ExtraHosts = ["host.docker.internal:host-gateway"],
                CapDrop = ["ALL"],
                SecurityOpt = ["no-new-privileges:true"],
                Memory = 512 * 1024 * 1024,
                PidsLimit = 64
            }
        }, ct);

        try
        {
            if (!await docker.Containers.StartContainerAsync(created.ID, new ContainerStartParameters(), ct))
                throw new ProvisioningFailure("copy_runtime_start_failed");

            var wait = await docker.Containers.WaitContainerAsync(created.ID, ct);
            var logs = await docker.Containers.GetContainerLogsAsync(created.ID, false,
                new ContainerLogsParameters { ShowStdout = true, ShowStderr = true }, ct);
            var (stdout, stderr) = await logs.ReadOutputToEndAsync(ct);

            if (wait.StatusCode != 0)
            {
                var code = wait.StatusCode switch
                {
                    21 => "native_export_failed",
                    22 => "native_import_failed",
                    _ => "native_copy_failed"
                };
                throw new ProvisioningFailure(code);
            }

            var jsonLine = stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .LastOrDefault(line => line.TrimStart().StartsWith("{"));
            if (string.IsNullOrWhiteSpace(jsonLine))
                throw new ProvisioningFailure("native_import_proof_invalid");

            using var doc = JsonDocument.Parse(jsonLine);
            var hash = doc.RootElement.GetProperty("dumpSha256").GetString()!;
            var bytes = doc.RootElement.GetProperty("transferredBytes").GetInt64();
            var exportVer = doc.RootElement.GetProperty("exportToolVersion").GetString()!;
            var importVer = doc.RootElement.GetProperty("importToolVersion").GetString()!;

            if (bytes <= 0 || !Regex.IsMatch(hash, "^[a-f0-9]{64}$"))
                throw new ProvisioningFailure("native_import_proof_invalid");

            using var verifyClient = new MongoClient(new MongoClientSettings
            {
                Server = new MongoServerAddress(targetHost, targetPort),
                Credential = MongoCredential.CreateCredential("admin", request.Username, request.Password),
                ServerSelectionTimeout = TimeSpan.FromSeconds(5),
                ConnectTimeout = TimeSpan.FromSeconds(5)
            });

            var targetCollections = new List<string>();
            using (var cursor = await verifyClient.GetDatabase(request.DatabaseName).ListCollectionNamesAsync(cancellationToken: ct))
            {
                while (await cursor.MoveNextAsync(ct))
                {
                    foreach (var coll in cursor.Current)
                    {
                        if (!coll.StartsWith("system.", StringComparison.OrdinalIgnoreCase))
                            targetCollections.Add(coll);
                    }
                }
            }

            if (source.Collections.Length > 0 && targetCollections.Count == 0)
                throw new ProvisioningFailure("native_import_schema_unverified");

            return new CopyProof("mongodb-archive-v1", exportVer, importVer, hash, bytes, "BSON", "none", source.Collections.Length);
        }
        finally
        {
            try { await docker.Containers.RemoveContainerAsync(created.ID, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, CancellationToken.None); }
            catch { }
        }
    }
}
