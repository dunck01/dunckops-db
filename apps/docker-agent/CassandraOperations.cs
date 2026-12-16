using System.Globalization;
using Docker.DotNet;
using Docker.DotNet.Models;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

// Apache Cassandra 5.0 keyspace snapshot, commitlog collector and isolated verify-restore/restore-pitr. Same envelope/runtime contract as
// MongoOperations: 64KiB request, stdin-only secrets, read-only rootfs, owned-label cleanup, single gate.
internal sealed class CassandraOperations(IDockerClient docker, IConfiguration cfg)
{
    private const string DataPath = "/var/lib/cassandra";
    private const long RuntimeMemory = 2L * 1024 * 1024 * 1024;
    private readonly SemaphoreSlim gate = new(1, 1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 16
    };

    public async Task<IResult> CheckRestoreAdmissionAsync(CancellationToken ct)
    {
        try
        {
            var (_, _, nodeRequired) = EngineProvisioning.CassandraHeap(cfg);
            const long runtimeBudget = 1536L * 1024 * 1024;
            var available = (await File.ReadAllLinesAsync("/proc/meminfo", ct))
                .Where(line => line.StartsWith("MemAvailable:", StringComparison.Ordinal))
                .Sum(line => long.Parse(Regex.Match(line, @"\d+").Value) * 1024);
            if (available < nodeRequired + runtimeBudget)
                return Results.Json(new { code = "cassandra_insufficient_memory" }, statusCode: 422);
            return Results.NoContent();
        }
        catch (Exception)
        {
            return Results.StatusCode(503);
        }
    }

    public async Task<IResult> ExecuteAsync(string operation, HttpRequest http, CancellationToken ct)
    {
        Guid operationId = Guid.Empty;
        IResult Reply(int status, string state, object details)
        {
            if (status is < 200 or >= 300)
                Console.Error.WriteLine($"[cassandra-operations] engine=cassandra operation={operation} operationId={operationId} status={status} state={state} details={JsonSerializer.Serialize(details, Json)}");
            return Results.Json(new { operationId, engine = "cassandra", operation, state, details }, statusCode: status);
        }
        // Stopping an existing collector is always allowed: it releases source credentials.
        if (operation != "stop-log-collection" && (!bool.TryParse(cfg["MULTI_ENGINE_OPERATIONS_ENABLED"], out var enabled) || !enabled))
            return Reply(503, "disabled", new { code = "multi_engine_operations_disabled" });

        CassandraEnvelope envelope;
        object parameters;
        try
        {
            if (!http.HasJsonContentType() || http.ContentLength > 65536) throw new JsonException();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            using var body = new MemoryStream();
            var chunk = new byte[4096];
            try
            {
                int n;
                while ((n = await http.Body.ReadAsync(chunk, deadline.Token)) > 0)
                {
                    if (body.Length + n > 65536) throw new JsonException();
                    body.Write(chunk, 0, n);
                }
                using var doc = JsonDocument.Parse(body.GetBuffer().AsMemory(0, (int)body.Length));
                RejectDuplicateFields(doc.RootElement);
                envelope = doc.RootElement.Deserialize<CassandraEnvelope>(Json)!;
                operationId = envelope.OperationId;
                if (envelope.CompanyId == Guid.Empty || operationId == Guid.Empty) throw new JsonException();
                parameters = operation switch
                {
                    "snapshot" => envelope.Parameters.Deserialize<CassandraSnapshotParameters>(Json)!,
                    "start-log-collection" => envelope.Parameters.Deserialize<CassandraCollectionParameters>(Json)!,
                    "stop-log-collection" or "collection-status" => envelope.Parameters.Deserialize<CassandraStopParameters>(Json)!,
                    "verify-restore" => envelope.Parameters.Deserialize<CassandraVerifyParameters>(Json)!,
                    "restore-pitr" => envelope.Parameters.Deserialize<CassandraPitrParameters>(Json)!,
                    "restore-into" => envelope.Parameters.Deserialize<CassandraRestoreIntoParameters>(Json)!,
                    _ => throw new NotSupportedException()
                };
                if (parameters is CassandraSourceParameters s && (!SafeName(s.SourceContainer) ||
                    !EngineProvisioning.ValidCassandraIdentifiers(s.Username, s.Keyspace) ||
                    !SafeSecret(s.Password, 4096))) throw new JsonException();
                if (parameters is CassandraCollectionParameters c && c.SnapshotId == Guid.Empty ||
                    parameters is CassandraStopParameters stopRequest && stopRequest.CollectionId == Guid.Empty ||
                    parameters is CassandraVerifyParameters v && v.SnapshotId == Guid.Empty) throw new JsonException();
                // restore-into: snapshot only, or snapshot + sealed/collecting chain + inclusive UTC instant.
                if (parameters is CassandraRestoreIntoParameters into && (into.SnapshotId == Guid.Empty ||
                    into.CollectionId is { } chain && (chain == Guid.Empty || into.TargetTimeUtc is null ||
                        !Regex.IsMatch(into.TargetTimeUtc, "^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z\\z")) ||
                    into.CollectionId is null && into.TargetTimeUtc is not null))
                    throw new JsonException();
                if (parameters is CassandraPitrParameters pitr && (pitr.CollectionId == Guid.Empty ||
                    !Regex.IsMatch(pitr.TargetTimeUtc, "^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z\\z") ||
                    !DateTimeOffset.TryParse(pitr.TargetTimeUtc, out var date) || date.Offset != TimeSpan.Zero))
                    throw new JsonException();
            }
            finally
            {
                CryptographicOperations.ZeroMemory(chunk);
                CryptographicOperations.ZeroMemory(body.GetBuffer());
            }
        }
        catch (NotSupportedException) { return Reply(422, "unsupported", new { code = "unsupported_operation" }); }
        catch (Exception ex) when (ex is JsonException or IOException or OperationCanceledException or FormatException)
        {
            return Reply(400, "rejected", new { code = "invalid_request" });
        }
        if (operation == "collection-status")
        {
            // Status reads a read-only mount in this agent, never a runtime container or the operation gate.
            using var statusDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            statusDeadline.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                var final = await ReadCollectionStatusAsync(envelope.CompanyId, ((CassandraStopParameters)parameters).CollectionId, statusDeadline.Token);
                return Reply(200, final.State, final.Details);
            }
            catch (OperationCanceledException) { return Reply(504, "failed", new { code = "operation_timeout" }); }
            catch (Exception) { return Reply(422, "rejected", new { code = "cassandra_collection_state_unavailable" }); }
        }
        if (!gate.Wait(0)) return Reply(409, "rejected", new { code = "cassandra_operation_busy" });

        string? runtimeId = null;
        var retainCollector = false;
        var cleanupConfirmed = true;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(120));
        var token = timeout.Token;
        try
        {
            ContainerInspectResponse? controlled = null;
            if (parameters is CassandraStopParameters stop)
            {
                try { controlled = await docker.Containers.InspectContainerAsync(CollectorName(envelope.CompanyId, stop.CollectionId), token); }
                catch (DockerContainerNotFoundException) { /* A final manifest makes stop idempotent after removal. */ }
                if (controlled is not null)
                {
                    if (!HasLabel(controlled.Config.Labels, "pitr.cassandra-collector", "true") ||
                        !HasLabel(controlled.Config.Labels, "pitr.company-id", envelope.CompanyId.ToString("D")) ||
                        !HasLabel(controlled.Config.Labels, "pitr.collection-id", stop.CollectionId.ToString("D")))
                        return Reply(403, "rejected", new { code = "collector_not_owned" });
                    if (operation == "stop-log-collection")
                    {
                        await docker.Containers.StopContainerAsync(controlled.ID, new ContainerStopParameters { WaitBeforeKillSeconds = 60 }, token);
                        controlled = await docker.Containers.InspectContainerAsync(controlled.ID, token);
                        if (controlled.State.Running) throw new CassandraRejected("collector_did_not_stop_cleanly");
                    }
                }
            }
            if (operation is "verify-restore" or "restore-pitr" or "restore-into")
            {
                var memory = (await File.ReadAllLinesAsync("/proc/meminfo", token))
                    .Where(line => line.StartsWith("MemAvailable:", StringComparison.Ordinal))
                    .Sum(line => long.Parse(Regex.Match(line, @"\d+").Value) * 1024);
                // 768 MiB server heap + about 512 MiB for native/JMX/Python + 256 MiB headroom = 1.5 GiB
                // admission budget. The 2 GiB cgroup ceiling allows transient growth; it is not a reservation.
                if (memory < 1536L * 1024 * 1024)
                    throw new CassandraRejected("cassandra_insufficient_memory");
            }

            ContainerInspectResponse? source = null;
            string? sourceVolume = null;
            if (parameters is CassandraSourceParameters snapshotParameters)
            {
                source = await docker.Containers.InspectContainerAsync(snapshotParameters.SourceContainer, token);
                sourceVolume = await ValidateSourceAsync(source, envelope.CompanyId, token);
            }
            var backupVolume = cfg["DUNCKOPS_LOCAL_BACKUP_VOLUME"] ?? "dunckops-local-backups";
            if (!SafeName(backupVolume) || source?.Mounts.Any(m => m.Name == backupVolume) == true)
                throw new CassandraRejected("invalid_backup_volume");
            var storage = await docker.Volumes.InspectAsync(backupVolume, token);
            if (storage.Driver != "local" || storage.Options?.Count > 0)
                throw new CassandraRejected("local_backup_volume_required");
            var image = await RuntimeImageCache.EnsureAsync(docker, cfg, cfg["CASSANDRA_OPERATIONS_RUNTIME_IMAGE"] ??
                "dunckops-cassandra-operations-runtime:development", token);
            if (!Regex.IsMatch(image.ID, "^sha256:[a-f0-9]{64}$") ||
                image.Config.Volumes?.Keys.Any(x => x != DataPath) == true)
                throw new CassandraRejected("invalid_runtime_image");
            var collector = operation == "start-log-collection";
            if (collector)
            {
                var candidates = await docker.Containers.ListContainersAsync(new ContainersListParameters
                {
                    All = true, Filters = new Dictionary<string, IDictionary<string, bool>>
                    { ["label"] = new Dictionary<string, bool> { ["pitr.cassandra-collector=true"] = true } }
                }, token);
                foreach (var candidate in candidates.Where(c => c.State is "running" or "created" or "restarting" or "paused"))
                {
                    var existing = await docker.Containers.InspectContainerAsync(candidate.ID, token);
                    if (HasLabel(existing.Config.Labels, "pitr.source-container-id", source!.ID) ||
                        HasLabel(existing.Config.Labels, "pitr.source-volume", sourceVolume!) ||
                        existing.Mounts.Any(m => m.Destination == "/source" && m.Name == sourceVolume))
                        throw new CassandraRejected("cassandra_collector_already_running");
                }
            }
            var name = collector ? CollectorName(envelope.CompanyId, operationId) : "pitr-cassandra-runtime-" + Guid.NewGuid().ToString("N");
            try
            {
                await docker.Containers.InspectContainerAsync(name, token);
                throw new CassandraRejected("runtime_already_exists");
            }
            catch (DockerContainerNotFoundException) { }
            runtimeId = name;
            var labels = new Dictionary<string, string>
            {
                ["pitr.cassandra-runtime"] = "true", ["pitr.company-id"] = envelope.CompanyId.ToString("D"),
                ["pitr.operation-id"] = operationId.ToString("D")
            };
            if (collector)
            {
                labels["pitr.cassandra-collector"] = "true";
                labels["pitr.collection-id"] = operationId.ToString("D");
                labels["pitr.source-container-id"] = source!.ID;
                labels["pitr.source-volume"] = sourceVolume!;
            }
            var mounts = new List<Mount>
            {
                new() { Type = "volume", Source = backupVolume, Target = "/backups", VolumeOptions = new VolumeOptions { NoCopy = true } }
            };
            // Snapshot reads hard links read-only. The collector also unlinks collected segments from
            // commitlog_archive (the runtime touches nothing else in the volume).
            if (sourceVolume is not null)
                // restore-into stages sstables in the destination volume before nodetool import.
                mounts.Add(new Mount { Type = "volume", Source = sourceVolume, Target = "/source", ReadOnly = !collector && operation != "restore-into",
                    VolumeOptions = new VolumeOptions { NoCopy = true } });
            CreateContainerResponse created;
            try
            {
                created = await docker.Containers.CreateContainerAsync(new CreateContainerParameters
                {
                    Name = name, Image = image.ID, User = "0:0", OpenStdin = true, StdinOnce = true,
                    // network none leaves the container hostname unresolvable; Cassandra aborts at startup without it.
                    Hostname = source is null ? "localhost" : null,
                    AttachStdin = true, AttachStdout = true, AttachStderr = true, Labels = labels,
                    Env = ["HOME=/tmp", "TZ=UTC"],
                    HostConfig = new HostConfig
                    {
                        NetworkMode = source is null ? "none" : "container:" + source.ID,
                        ReadonlyRootfs = true, CapDrop = ["ALL"],
                        // Source files belong to the cassandra uid: read for snapshot, archive cleanup for the collector.
                        CapAdd = source is null ? null : collector ? ["DAC_OVERRIDE"] : operation == "restore-into" ? ["DAC_OVERRIDE", "CHOWN"] : ["DAC_READ_SEARCH"],
                        SecurityOpt = ["no-new-privileges:true"],
                        PidsLimit = 512, Memory = RuntimeMemory, LogConfig = new LogConfig { Type = "none" },
                        RestartPolicy = new RestartPolicy { Name = RestartPolicyKind.No },
                        Tmpfs = new Dictionary<string, string>
                        {
                            ["/run/cassandra-operations"] = "rw,nosuid,noexec,size=64m,mode=0700",
                            // JNA/netty extract native libraries here; exec is required.
                            ["/tmp"] = "rw,exec,nosuid,size=256m,mode=1777",
                            [DataPath] = "rw,nosuid,noexec,size=1m,mode=0700"
                        },
                        Mounts = mounts
                    }
                }, token);
            }
            catch (DockerApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Conflict)
            {
                runtimeId = null;
                throw;
            }
            runtimeId = created.ID;
            using var attachConfig = new DockerClientConfiguration(docker.Configuration.EndpointBaseUri,
                credentials: new AttachCredentials(), defaultHttpRequestHeaders:
                new Dictionary<string, string> { ["Connection"] = "Upgrade", ["Upgrade"] = "tcp" });
            using var attachClient = attachConfig.CreateClient();
            using var output = await attachClient.Containers.AttachContainerAsync(runtimeId, false,
                new ContainerAttachParameters { Stream = true, Stdout = true, Stderr = true, Logs = "0" }, token);
            using (var input = await attachClient.Containers.AttachContainerAsync(runtimeId, false,
                new ContainerAttachParameters { Stream = true, Stdin = true, Logs = "0" }, token))
            {
                await docker.Containers.StartContainerAsync(runtimeId, new ContainerStartParameters(), token);
                var payload = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    envelope.CompanyId, envelope.OperationId, operation, parameters,
                    sourceContainerId = source?.ID, runtimeImageId = image.ID,
                    collectorRunning = controlled?.State.Running == true,
                    collectorExitCode = controlled is null || controlled.State.Running ? (long?)null : controlled.State.ExitCode
                }, Json);
                try
                {
                    await input.WriteAsync(payload, 0, payload.Length, token);
                    await input.WriteAsync(new byte[] { 10 }, 0, 1, token);
                    input.CloseWrite();
                }
                finally { CryptographicOperations.ZeroMemory(payload); }
            }
            using var response = new MemoryStream();
            var buffer = new byte[8192];
            long total = 0;
            while (true)
            {
                var read = await output.ReadOutputAsync(buffer, 0, buffer.Length, token);
                if (read.EOF) break;
                total += read.Count;
                if (total > 65536) throw new CassandraRejected("runtime_output_limit");
                if (read.Target == MultiplexedStream.TargetStream.StandardOut)
                {
                    response.Write(buffer, 0, read.Count);
                    if (collector && buffer.AsSpan(0, read.Count).Contains((byte)10)) break;
                }
            }
            using var result = JsonDocument.Parse(response.GetBuffer().AsMemory(0, (int)response.Length));
            var root = result.RootElement;
            if (root.GetProperty("operationId").GetString() != operationId.ToString("D") ||
                root.GetProperty("engine").GetString() != "cassandra" || root.GetProperty("operation").GetString() != operation ||
                root.GetProperty("details").ValueKind != JsonValueKind.Object)
                throw new CassandraRejected("invalid_runtime_response");
            var state = root.GetProperty("state").GetString();
            if (collector && state == "running")
            {
                var active = await docker.Containers.InspectContainerAsync(runtimeId, token);
                if (!active.State.Running) throw new CassandraRejected("collector_not_running");
                retainCollector = true;
                return Results.Json(root.Clone(), statusCode: 202);
            }
            var exit = await docker.Containers.WaitContainerAsync(runtimeId, token);
            var completed = exit.StatusCode == 0 && (state is "completed" or "waiting-for-schema" ||
                parameters is CassandraStopParameters && state is "stopped" or "failed" or "running");
            // The runtime has now read and validated the final manifest. Only then remove the collector.
            if (completed && operation == "stop-log-collection" && state is "stopped" or "failed" && controlled is not null)
            {
                try { await docker.Containers.RemoveContainerAsync(controlled.ID, new ContainerRemoveParameters { RemoveVolumes = true }, token); }
                catch (DockerContainerNotFoundException) { /* Final manifest already proved the outcome. */ }
            }
            if (!completed)
                Console.Error.WriteLine($"[cassandra-operations] engine=cassandra operation={operation} operationId={operationId} status=422 state={state} exit={exit.StatusCode} details={root.GetProperty("details").GetRawText()}");
            return Results.Json(root.Clone(), statusCode: completed ? 200 : 422);
        }
        catch (CassandraRejected ex)
        {
            Console.Error.WriteLine($"[cassandra-operations] engine=cassandra operation={operation} operationId={operationId} code={ex.Code}");
            return Reply(ex.Code == "source_not_authorized" ? 403 : 422, "rejected", new { code = ex.Code });
        }
        catch (OperationCanceledException) { return Reply(504, "failed", new { code = "operation_timeout" }); }
        catch (DockerContainerNotFoundException) { return Reply(403, "rejected", new { code = "container_not_authorized" }); }
        catch (DockerImageNotFoundException) { return Reply(503, "failed", new { code = "runtime_image_unavailable" }); }
        catch (Exception) { return Reply(502, "failed", new { code = "cassandra_operation_failed" }); }
        finally
        {
            if (runtimeId is not null && !retainCollector)
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                try
                {
                    var owned = await docker.Containers.InspectContainerAsync(runtimeId, cleanup.Token);
                    if (!HasLabel(owned.Config.Labels, "pitr.cassandra-runtime", "true") ||
                        !HasLabel(owned.Config.Labels, "pitr.company-id", envelope.CompanyId.ToString("D")) ||
                        !HasLabel(owned.Config.Labels, "pitr.operation-id", operationId.ToString("D")))
                        throw new InvalidOperationException();
                    await docker.Containers.StopContainerAsync(runtimeId,
                        new ContainerStopParameters { WaitBeforeKillSeconds = 60 }, cleanup.Token);
                    await docker.Containers.RemoveContainerAsync(runtimeId,
                        new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, cleanup.Token);
                }
                catch (DockerContainerNotFoundException) { }
                catch (Exception) { cleanupConfirmed = false; }
            }
            // An unconfirmed orphan may still hold source credentials; keep the gate closed.
            if (cleanupConfirmed) gate.Release();
        }
    }

    private async Task<(string State, object Details)> ReadCollectionStatusAsync(Guid companyId, Guid collectionId, CancellationToken ct)
    {
        ContainerInspectResponse? collector = null;
        try { collector = await docker.Containers.InspectContainerAsync(CollectorName(companyId, collectionId), ct); }
        catch (DockerContainerNotFoundException) { }
        if (collector is not null && (!HasLabel(collector.Config.Labels, "pitr.cassandra-collector", "true") ||
            !HasLabel(collector.Config.Labels, "pitr.company-id", companyId.ToString("D")) ||
            !HasLabel(collector.Config.Labels, "pitr.collection-id", collectionId.ToString("D"))))
            throw new InvalidDataException();
        var volumeName = cfg["DUNCKOPS_LOCAL_BACKUP_VOLUME"] ?? "dunckops-local-backups";
        if (!SafeName(volumeName)) throw new InvalidDataException();
        var volume = await docker.Volumes.InspectAsync(volumeName, ct);
        if (volume.Driver != "local" || volume.Options?.Count > 0) throw new InvalidDataException();
        // Compose/remote installs mount /backups read-only. Native agents can use the daemon's local path.
        var root = cfg["CASSANDRA_BACKUP_READ_DIRECTORY"] ?? (Directory.Exists("/backups") ? "/backups" : volume.Mountpoint);
        using var manifest = JsonDocument.Parse(await CassandraManifestReader.ReadAsync(root, companyId, collectionId, ct),
            new JsonDocumentOptions { MaxDepth = 32 });
        var m = manifest.RootElement;
        RejectDuplicateFields(m);
        if (m.GetProperty("companyId").GetString() != companyId.ToString("D") ||
            m.GetProperty("collectionId").GetString() != collectionId.ToString("D") ||
            m.GetProperty("engine").GetString() != "cassandra" || m.GetProperty("format").GetString() != "cassandra-sealed-commitlog-chain")
            throw new InvalidDataException();
        var state = m.GetProperty("state").GetString();
        if (state is not ("collecting" or "stopped" or "failed")) throw new InvalidDataException();
        var code = state == "failed" ? m.GetProperty("code").GetString() : null;
        if (state == "failed" && (code is null || !Regex.IsMatch(code, "\\A[a-z][a-z0-9_]{0,95}\\z")))
            throw new InvalidDataException();
        var coverage = m.TryGetProperty("coverageEndUtc", out var end) && end.ValueKind != JsonValueKind.Null ? end.GetString() : null;
        if (coverage is not null && !DateTimeOffset.TryParseExact(coverage, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out _)) throw new InvalidDataException();
        if (state == "collecting" && collector?.State.Running != true)
        {
            if (collector is null) throw new InvalidDataException(); // Absence never seals a non-final manifest.
            state = "failed";
            code = "collector_did_not_stop_cleanly";
        }
        if (state == "stopped" && collector is not null && !collector.State.Running && collector.State.ExitCode != 0)
        {
            state = "failed";
            code = "collector_did_not_stop_cleanly";
        }
        // Read-only status does not mutate manifests; explicit stop persists any inferred failed state.
        return (state == "collecting" ? "running" : state,
            new { collectionId, snapshotId = m.GetProperty("snapshotId").GetGuid(),
                snapshotManifestSha256 = m.GetProperty("snapshotManifestSha256").GetString(),
                sourceContainerId = m.GetProperty("sourceContainerId").GetString(), keyspace = m.GetProperty("keyspace").GetString(),
                sealedSegmentCount = m.GetProperty("segments").GetArrayLength(),
                coverageVerified = false, coverageEndUtc = coverage, code });
    }

    private async Task<string> ValidateSourceAsync(ContainerInspectResponse source, Guid companyId, CancellationToken ct)
    {
        var labels = source.Config.Labels;
        if (!HasLabel(labels, "pitr.managed", "true") || !HasLabel(labels, "pitr.company-id", companyId.ToString("D")))
            throw new CassandraRejected("source_not_authorized");
        if (!source.State.Running || source.State.Paused || source.State.Restarting ||
            labels.Keys.Any(k => k.StartsWith("com.docker.swarm.") || k.StartsWith("io.kubernetes.")) ||
            source.HostConfig.NetworkMode is "host" or "none" || source.HostConfig.NetworkMode.StartsWith("container:") ||
            source.HostConfig.Privileged ||
            (source.HostConfig.Tmpfs?.Count > 0 && !(source.HostConfig.Tmpfs.Count == 1 &&
                source.HostConfig.Tmpfs.TryGetValue("/run/engine-provisioning", out var bootstrap) && bootstrap == "rw,noexec,nosuid,size=1m,mode=0700")) ||
            source.Mounts.Count != 1 || source.Mounts[0].Destination != DataPath)
            throw new CassandraRejected("unsupported_source_layout");
        var image = await docker.Images.InspectImageAsync(source.Image, ct);
        if (image.RepoTags?.Any(t => Regex.IsMatch(t, "^(cassandra|docker.io/library/cassandra):5\\.0(\\.[0-9]+)?$")) != true ||
            image.RepoDigests?.Any(d => Regex.IsMatch(d, "^(cassandra|docker.io/library/cassandra)@sha256:[a-f0-9]{64}$")) != true)
            throw new CassandraRejected("official_cassandra_50_image_required");
        var mount = source.Mounts[0];
        if (mount.Type != "volume" || !mount.RW || !SafeName(mount.Name))
            throw new CassandraRejected("local_named_datadir_required");
        var volume = await docker.Volumes.InspectAsync(mount.Name, ct);
        if (volume.Driver != "local" || volume.Options?.Count > 0 || volume.Mountpoint != mount.Source)
            throw new CassandraRejected("local_named_datadir_required");
        return mount.Name;
    }

    private static string CollectorName(Guid company, Guid collection) => $"pitr-cassandra-collector-{company:N}-{collection:N}";
    private static bool HasLabel(IDictionary<string, string>? labels, string key, string value) =>
        labels is not null && labels.TryGetValue(key, out var actual) && actual == value;
    private static bool SafeName(string s) => s is not null && Regex.IsMatch(s, "^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,127}$");
    private static bool SafeSecret(string s, int max) => !string.IsNullOrEmpty(s) && s.Length <= max && !s.Any(char.IsControl);
    private static void RejectDuplicateFields(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) return;
        var fields = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in value.EnumerateObject())
        {
            if (!fields.Add(field.Name)) throw new JsonException();
            RejectDuplicateFields(field.Value);
        }
    }
    private sealed class CassandraRejected(string code) : Exception { public string Code { get; } = code; }
    private sealed class AttachCredentials : Credentials
    {
        public override bool IsTlsCredentials() => false;
        public override HttpMessageHandler GetHandler(HttpMessageHandler innerHandler) => new UpgradeHandler(innerHandler);
    }
    private sealed class UpgradeHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = await base.SendAsync(request, ct);
            if (response.StatusCode == System.Net.HttpStatusCode.SwitchingProtocols)
                response.StatusCode = System.Net.HttpStatusCode.OK;
            return response;
        }
    }
}

internal sealed record CassandraEnvelope(
    [property: JsonRequired] Guid CompanyId,
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] JsonElement Parameters);
internal abstract record CassandraSourceParameters(
    [property: JsonRequired] string SourceContainer,
    [property: JsonRequired] string Keyspace,
    [property: JsonRequired] string Username,
    [property: JsonRequired] string Password);
internal sealed record CassandraSnapshotParameters(string SourceContainer, string Keyspace, string Username, string Password)
    : CassandraSourceParameters(SourceContainer, Keyspace, Username, Password);
internal sealed record CassandraCollectionParameters(string SourceContainer, string Keyspace, string Username, string Password,
    [property: JsonRequired] Guid SnapshotId) : CassandraSourceParameters(SourceContainer, Keyspace, Username, Password);
internal sealed record CassandraStopParameters([property: JsonRequired] Guid CollectionId);
// SourceContainer/Keyspace/credentials identify the DESTINATION managed database (new, empty keyspace).
internal sealed record CassandraRestoreIntoParameters(string SourceContainer, string Keyspace, string Username, string Password,
    [property: JsonRequired] Guid SnapshotId, Guid? CollectionId, string? TargetTimeUtc)
    : CassandraSourceParameters(SourceContainer, Keyspace, Username, Password);
internal record CassandraVerifyParameters([property: JsonRequired] Guid SnapshotId);
internal sealed record CassandraPitrParameters(Guid SnapshotId, [property: JsonRequired] Guid CollectionId,
    [property: JsonRequired] string TargetTimeUtc) : CassandraVerifyParameters(SnapshotId);
