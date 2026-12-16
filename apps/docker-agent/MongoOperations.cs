using Docker.DotNet;
using Docker.DotNet.Models;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

internal sealed class MongoOperations(IDockerClient docker, IConfiguration cfg)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 16
    };

    public async Task<IResult> CheckSnapshotAbsenceAsync(Guid companyId, Guid snapshotId, CancellationToken ct)
    {
        if (companyId == Guid.Empty || snapshotId == Guid.Empty) return Results.BadRequest();
        if (!gate.Wait(0)) return Results.Conflict();
        try
        {
            var self = await docker.Containers.InspectContainerAsync(Environment.MachineName, ct);
            var volume = cfg["DUNCKOPS_LOCAL_BACKUP_VOLUME"] ?? "dunckops-local-backups";
            if (self.Mounts?.Any(m => m.Type == "volume" && m.Name == volume && m.Destination == "/backups") != true)
                return Results.Conflict();

            var runtimes = await docker.Containers.ListContainersAsync(new ContainersListParameters
            {
                All = true,
                Filters = new Dictionary<string, IDictionary<string, bool>>
                {
                    ["label"] = new Dictionary<string, bool> { [$"pitr.operation-id={snapshotId:D}"] = true }
                }
            }, ct);
            if (runtimes.Count != 0) return Results.Conflict();

            var root = "/backups";
            if (File.GetAttributes(root) != FileAttributes.Directory) return Results.Conflict();
            foreach (var companyFormat in new[] { companyId.ToString("D"), companyId.ToString("N") })
            {
                var snapshotsDir = Path.Combine(root, "mongodb", companyFormat, "snapshots");
                if (PathAttributes(snapshotsDir) is null) continue;
                if (PathAttributes(snapshotsDir) != FileAttributes.Directory) return Results.Conflict();
                foreach (var snapFormat in new[] { snapshotId.ToString("D"), snapshotId.ToString("N") })
                {
                    var path = Path.Combine(snapshotsDir, snapFormat);
                    if (PathAttributes(path) is not null || PathAttributes(path + ".staging") is not null)
                        return Results.Conflict();
                }
            }
            return Results.NoContent();
        }
        catch (Exception ex) when (ex is DockerApiException or IOException or UnauthorizedAccessException)
        {
            return Results.Conflict();
        }
        finally { gate.Release(); }
    }

    private static FileAttributes? PathAttributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public async Task<IResult> ExecuteAsync(string operation, HttpRequest http, CancellationToken ct)
    {
        Guid operationId = Guid.Empty;
        IResult Reply(int status, string state, object details)
        {
            if (status is < 200 or >= 300)
                Console.Error.WriteLine($"[mongo-operations] engine=mongodb operation={operation} operationId={operationId} status={status} state={state} details={JsonSerializer.Serialize(details, Json)}");
            return Results.Json(new
            {
                operationId, engine = "mongodb", operation, state, details
            }, statusCode: status);
        }
        if (operation != "stop-log-collection" &&
            (!bool.TryParse(cfg["MULTI_ENGINE_OPERATIONS_ENABLED"], out var enabled) || !enabled))
            return Reply(503, "disabled", new { code = "multi_engine_operations_disabled" });

        MongoEnvelope envelope;
        object parameters;
        MongoSourceParameters? sourceParameters = null;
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
                envelope = doc.RootElement.Deserialize<MongoEnvelope>(Json)!;
                operationId = envelope.OperationId;
                if (envelope.CompanyId == Guid.Empty || operationId == Guid.Empty) throw new JsonException();
                parameters = operation switch
                {
                    "snapshot" => envelope.Parameters.Deserialize<MongoSnapshotParameters>(Json)!,
                    "start-log-collection" => envelope.Parameters.Deserialize<MongoCollectionParameters>(Json)!,
                    "stop-log-collection" => envelope.Parameters.Deserialize<MongoStopParameters>(Json)!,
                    "verify-restore" => envelope.Parameters.Deserialize<MongoVerifyParameters>(Json)!,
                    "restore-pitr" => envelope.Parameters.Deserialize<MongoPitrParameters>(Json)!,
                    "configure-standby" => envelope.Parameters.Deserialize<MongoStandbyParameters>(Json)!,
                    "restore-into" => envelope.Parameters.Deserialize<MongoIntoParameters>(Json)!,
                    "collection-status" => envelope.Parameters.Deserialize<MongoCoverageParameters>(Json)!,
                    _ => throw new NotSupportedException()
                };
                sourceParameters = parameters as MongoSourceParameters;
                if (sourceParameters is not null && (!SafeName(sourceParameters.SourceContainer) ||
                    !SafeName(sourceParameters.ReplicaSet) || !SafeSecret(sourceParameters.Username, 256) ||
                    !SafeSecret(sourceParameters.Password, 4096))) throw new JsonException();
                if (parameters is MongoCollectionParameters c && c.SnapshotId == Guid.Empty ||
                    parameters is MongoStopParameters s && s.CollectionId == Guid.Empty ||
                    parameters is MongoVerifyParameters v && v.SnapshotId == Guid.Empty) throw new JsonException();
                if (parameters is MongoPitrParameters p)
                {
                    if (p.CollectionId == Guid.Empty || (p.TargetTimeUtc is null) == (p.TargetClusterTime is null))
                        throw new JsonException();
                    if (p.TargetTimeUtc is not null && (!Regex.IsMatch(p.TargetTimeUtc,
                        "^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z\\z") ||
                        !DateTimeOffset.TryParse(p.TargetTimeUtc, out var date) || date.Offset != TimeSpan.Zero ||
                        date.Ticks % TimeSpan.TicksPerSecond != 0 || date.ToUnixTimeSeconds() < 0 ||
                        date.ToUnixTimeSeconds() > uint.MaxValue)) throw new JsonException();
                }
                if (parameters is MongoIntoParameters into && (into.SnapshotId == Guid.Empty ||
                    (into.CollectionId is null) != (into.TargetTimeUtc is null) || into.CollectionId == Guid.Empty ||
                    into.TargetTimeUtc is not null && !Regex.IsMatch(into.TargetTimeUtc, "^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z\\z") ||
                    !Regex.IsMatch(into.SourceDatabase, "^[a-zA-Z0-9_-]{1,63}$") || !Regex.IsMatch(into.TargetDatabase, "^[a-zA-Z0-9_-]{1,63}$")))
                    throw new JsonException();
                if (parameters is MongoCoverageParameters coverage && (coverage.CollectionId == Guid.Empty || coverage.SnapshotId == Guid.Empty))
                    throw new JsonException();
                if (parameters is MongoStandbyParameters standby &&
                    (!standby.AllowReplicaSetReconfigure || standby.SecondaryDelaySecs < 0 ||
                     standby.SecondaryDelaySecs > 86400 || !SafeName(standby.TargetContainer) ||
                     standby.TargetContainer == standby.SourceContainer ||
                     !Regex.IsMatch(standby.TargetMemberHost, "^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,127}:27017$")))
                    throw new JsonException();
            }
            finally
            {
                CryptographicOperations.ZeroMemory(chunk);
                CryptographicOperations.ZeroMemory(body.GetBuffer());
            }
        }
        catch (NotSupportedException)
        {
            return Reply(422, "unsupported", new { code = "unsupported_operation" });
        }
        catch (Exception ex) when (ex is JsonException or IOException or OperationCanceledException or FormatException)
        {
            return Reply(400, "rejected", new { code = "invalid_request" });
        }
        // Read-only coverage never waits behind (or blocks) a mutating operation.
        var gated = operation != "collection-status";
        if (gated && !gate.Wait(0)) return Reply(409, "rejected", new { code = "mongo_operation_busy" });

        string? runtimeId = null;
        var retainCollector = false;
        var cleanupConfirmed = true;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(60));
        var token = timeout.Token;
        try
        {
            ContainerInspectResponse? owned = null;
            if (parameters is MongoStopParameters missing)
            {
                // No container: nothing collects under this id (host reboot or earlier removal). The runtime below then
                // seals the chain as failed and the stop is definitive (collector_failed_stopped).
                try { owned = await docker.Containers.InspectContainerAsync(CollectorName(envelope.CompanyId, missing.CollectionId), token); }
                catch (DockerContainerNotFoundException) { }
            }
            if (parameters is MongoStopParameters stop && owned is not null)
            {
                var name = CollectorName(envelope.CompanyId, stop.CollectionId);
                var ownedLabels = owned.Config.Labels;
                if (!HasLabel(ownedLabels, "pitr.mongo-collector", "true") ||
                    !HasLabel(ownedLabels, "pitr.company-id", envelope.CompanyId.ToString("D")) ||
                    !HasLabel(ownedLabels, "pitr.collection-id", stop.CollectionId.ToString("D")))
                    return Reply(403, "rejected", new { code = "collector_not_owned" });
                // A collector that already exited with failure recorded its own terminal 'failed' manifest.
                var alreadyFailed = !owned.State.Running && owned.State.ExitCode != 0;
                await docker.Containers.StopContainerAsync(owned.ID,
                    new ContainerStopParameters { WaitBeforeKillSeconds = 30 }, token);
                // Exit 137 is not a sealed collection. Runtime manifest remains collecting
                // and PITR rejects it; stop never reports native coverage as verified.
                var stopped = await docker.Containers.InspectContainerAsync(owned.ID, token);
                if (stopped.State.Running)
                    return Reply(422, "failed", new { code = "collector_did_not_stop_cleanly" });
                await docker.Containers.RemoveContainerAsync(owned.ID,
                    new ContainerRemoveParameters { RemoveVolumes = true }, token);
                if (stopped.State.ExitCode != 0)
                    return Reply(422, "failed", new { code = alreadyFailed ? "collector_failed_stopped" : "collector_did_not_stop_cleanly" });
                return Reply(200, "stopped", new { collectionId = stop.CollectionId, coverageVerified = false });
            }

            ContainerInspectResponse? source = null;
            string? targetAddress = null;
            if (sourceParameters is not null)
            {
                source = await docker.Containers.InspectContainerAsync(sourceParameters.SourceContainer, token);
                await ValidateSourceAsync(source, envelope.CompanyId, token);
            }
            if (parameters is MongoStandbyParameters standbyParameters)
            {
                var target = await docker.Containers.InspectContainerAsync(standbyParameters.TargetContainer, token);
                await ValidateSourceAsync(target, envelope.CompanyId, token);
                if (source!.Mounts.Select(m => m.Name).Intersect(target.Mounts.Select(m => m.Name), StringComparer.Ordinal).Any())
                    throw new MongoRejected("standby_source_volume_collision");
                if (target.ID == source!.ID || !HasLabel(target.Config.Labels, "pitr.mongo-standby", "true") ||
                    standbyParameters.TargetMemberHost != target.Config.Hostname + ":27017")
                    throw new MongoRejected("dedicated_standby_required");
                var sharedNetworks = source.NetworkSettings.Networks.Keys.Intersect(target.NetworkSettings.Networks.Keys).ToArray();
                if (sharedNetworks.Length != 1 || sharedNetworks[0] == "bridge")
                    throw new MongoRejected("dedicated_shared_network_required");
                targetAddress = target.NetworkSettings.Networks[sharedNetworks[0]].IPAddress;
                if (!System.Net.IPAddress.TryParse(targetAddress, out _))
                    throw new MongoRejected("standby_address_invalid");
                if (target.Mounts.Any(m => m.Name == (cfg["DUNCKOPS_LOCAL_BACKUP_VOLUME"] ?? "dunckops-local-backups")))
                    throw new MongoRejected("standby_backup_volume_collision");
            }
            var backupVolume = cfg["DUNCKOPS_LOCAL_BACKUP_VOLUME"] ?? "dunckops-local-backups";
            if (!SafeName(backupVolume) || source?.Mounts.Any(m => m.Name == backupVolume) == true)
                throw new MongoRejected("invalid_backup_volume");
            // Require pre-provisioned storage. Never accidentally create a remote-driver volume.
            var storage = await docker.Volumes.InspectAsync(backupVolume, token);
            if (storage.Driver != "local" || storage.Options?.Count > 0)
                throw new MongoRejected("local_backup_volume_required");
            var image = await RuntimeImageCache.EnsureAsync(docker, cfg, cfg["MONGO_OPERATIONS_RUNTIME_IMAGE"] ??
                "dunckops-mongo-operations-runtime:development", token);
            if (!Regex.IsMatch(image.ID, "^sha256:[a-f0-9]{64}$") ||
                image.Config.Volumes?.Keys.Any(x => x is not ("/data/db" or "/data/configdb")) == true)
                throw new MongoRejected("invalid_runtime_image");
            var collector = operation == "start-log-collection";
            runtimeId = collector ? CollectorName(envelope.CompanyId, operationId) : "pitr-mongo-runtime-" + Guid.NewGuid().ToString("N");
            var labels = new Dictionary<string, string>
            {
                ["pitr.mongo-runtime"] = "true", ["pitr.company-id"] = envelope.CompanyId.ToString("D"),
                ["pitr.operation-id"] = operationId.ToString("D")
            };
            if (collector)
            {
                labels["pitr.mongo-collector"] = "true";
                labels["pitr.collection-id"] = operationId.ToString("D");
            }
            // Check before creation, then keep the owned name for ambiguous timeout cleanup.
            var nameToCreate = runtimeId;
            try
            {
                await docker.Containers.InspectContainerAsync(nameToCreate, token);
                runtimeId = null;
                throw new MongoRejected("runtime_already_exists");
            }
            catch (DockerContainerNotFoundException) { }
            CreateContainerResponse created;
            try
            {
                created = await docker.Containers.CreateContainerAsync(new CreateContainerParameters
                {
                    Name = nameToCreate, Image = image.ID, User = "0:0", OpenStdin = true, StdinOnce = true,
                    AttachStdin = true, AttachStdout = true, AttachStderr = true, Labels = labels,
                    HostConfig = new HostConfig
                    {
                        NetworkMode = source is null ? "none" : "container:" + source.ID,
                        ReadonlyRootfs = true, CapDrop = ["ALL"], SecurityOpt = ["no-new-privileges:true"],
                        PidsLimit = 128, Memory = 2L * 1024 * 1024 * 1024, LogConfig = new LogConfig { Type = "none" },
                        RestartPolicy = new RestartPolicy { Name = RestartPolicyKind.No },
                        Tmpfs = new Dictionary<string, string>
                        {
                            ["/run/mongo-operations"] = "rw,nosuid,noexec,size=1024m,mode=0700",
                            ["/tmp"] = "rw,nosuid,noexec,size=64m,mode=1777",
                            ["/data/db"] = "rw,nosuid,noexec,size=1m,mode=0700",
                            ["/data/configdb"] = "rw,nosuid,noexec,size=1m,mode=0700"
                        },
                        Mounts = [new Mount { Type = "volume", Source = backupVolume, Target = "/backups",
                            VolumeOptions = new VolumeOptions { NoCopy = true } }]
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
                credentials: new MongoAttachCredentials(), defaultHttpRequestHeaders:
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
                    sourceContainerId = source?.ID, runtimeImageId = image.ID, targetAddress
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
            using var stderrStream = new MemoryStream();
            var buffer = new byte[8192];
            long total = 0;
            while (true)
            {
                var read = await output.ReadOutputAsync(buffer, 0, buffer.Length, token);
                if (read.EOF) break;
                if (read.Target == MultiplexedStream.TargetStream.StandardOut)
                {
                    total += read.Count;
                    if (total > 65536) throw new MongoRejected("runtime_output_limit");
                    response.Write(buffer, 0, read.Count);
                    if (collector && buffer.AsSpan(0, read.Count).Contains((byte)10)) break;
                }
                else if (read.Target == MultiplexedStream.TargetStream.StandardError && stderrStream.Length < 4096)
                {
                    var take = (int)Math.Min(read.Count, 4096 - stderrStream.Length);
                    stderrStream.Write(buffer, 0, take);
                }
            }
            if (response.Length == 0)
            {
                var failedExit = await docker.Containers.WaitContainerAsync(runtimeId, token);
                var errText = System.Text.Encoding.UTF8.GetString(stderrStream.GetBuffer(), 0, (int)stderrStream.Length).Trim();
                var summary = errText.Length > 600 ? errText[^600..] : errText;
                Console.Error.WriteLine($"[mongo-operations] engine=mongodb operation={operation} operationId={operationId} empty stdout exit={failedExit.StatusCode} stderr={summary.Replace('\n', ' ').Replace('\r', ' ')}");
                var code = summary.Contains("PermissionError", StringComparison.OrdinalIgnoreCase) || summary.Contains("Permission denied", StringComparison.OrdinalIgnoreCase)
                    ? "mongo_backup_path_not_writable" : "mongo_operation_failed";
                return Reply(502, "failed", new { code });
            }
            JsonDocument result;
            try { result = JsonDocument.Parse(response.GetBuffer().AsMemory(0, (int)response.Length)); }
            catch (JsonException ex)
            {
                var errText = System.Text.Encoding.UTF8.GetString(stderrStream.GetBuffer(), 0, (int)stderrStream.Length).Trim();
                var summary = errText.Length > 600 ? errText[^600..] : errText;
                Console.Error.WriteLine($"[mongo-operations] engine=mongodb operation={operation} operationId={operationId} invalid_json={ex.Message} stderr={summary.Replace('\n', ' ').Replace('\r', ' ')}");
                return Reply(502, "failed", new { code = "mongo_operation_failed" });
            }
            using var resultScope = result;
            var root = result.RootElement;
            if (root.GetProperty("operationId").GetString() != operationId.ToString("D") ||
                root.GetProperty("engine").GetString() != "mongodb" || root.GetProperty("operation").GetString() != operation ||
                root.GetProperty("details").ValueKind != JsonValueKind.Object)
                throw new MongoRejected("invalid_runtime_response");
            var state = root.GetProperty("state").GetString();
            if (collector && state == "running")
            {
                var active = await docker.Containers.InspectContainerAsync(runtimeId, token);
                if (!active.State.Running) throw new MongoRejected("collector_not_running");
                retainCollector = true;
                return Results.Json(root.Clone(), statusCode: 202);
            }
            var exit = await docker.Containers.WaitContainerAsync(runtimeId, token);
            // The index still says "collecting" when a host reboot or a removal killed the collector without a final record.
            if (parameters is MongoCoverageParameters live && state == "collecting" && exit.StatusCode == 0)
            {
                var running = false;
                try { running = (await docker.Containers.InspectContainerAsync(CollectorName(envelope.CompanyId, live.CollectionId), token)).State.Running; }
                catch (DockerContainerNotFoundException) { }
                if (!running)
                {
                    var dead = System.Text.Json.Nodes.JsonNode.Parse(root.GetRawText())!;
                    dead["state"] = "failed";
                    dead["details"]!["code"] = "collector_not_running";
                    return Results.Json(dead, statusCode: 200);
                }
            }
            // The runtime exits 0 for a readable status, including a chain that failed (reported, not an error).
            var completed = (state == "completed" && exit.StatusCode == 0) || operation == "collection-status" && state is "collecting" or "stopped" or "failed" && exit.StatusCode == 0;
            if (!completed)
                Console.Error.WriteLine($"[mongo-operations] engine=mongodb operation={operation} operationId={operationId} status={(completed ? 200 : 422)} state={state} exit={exit.StatusCode} details={root.GetProperty("details").GetRawText()}");
            return Results.Json(root.Clone(), statusCode: completed ? 200 : 422);
        }
        catch (MongoRejected ex)
        {
            Console.Error.WriteLine($"[mongo-operations] engine=mongodb operation={operation} operationId={operationId} code={ex.Code}");
            return Reply(ex.Code == "source_not_authorized" ? 403 : 422, "rejected", new { code = ex.Code });
        }
        catch (OperationCanceledException) { return Reply(504, "failed", new { code = "operation_timeout" }); }
        catch (DockerContainerNotFoundException) { return Reply(403, "rejected", new { code = "container_not_authorized" }); }
        catch (DockerImageNotFoundException) { return Reply(503, "failed", new { code = "runtime_image_unavailable" }); }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[mongo-operations] engine=mongodb operation={operation} operationId={operationId} unhandled={ex.GetType().Name}: {ex.Message}");
            return Reply(502, "failed", new { code = "mongo_operation_failed" });
        }
        finally
        {
            if (runtimeId is not null && !retainCollector)
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                try
                {
                    var owned = await docker.Containers.InspectContainerAsync(runtimeId, cleanup.Token);
                    if (!HasLabel(owned.Config.Labels, "pitr.mongo-runtime", "true") ||
                        !HasLabel(owned.Config.Labels, "pitr.company-id", envelope.CompanyId.ToString("D")) ||
                        !HasLabel(owned.Config.Labels, "pitr.operation-id", operationId.ToString("D")))
                        throw new InvalidOperationException();
                    await docker.Containers.StopContainerAsync(runtimeId,
                        new ContainerStopParameters { WaitBeforeKillSeconds = 30 }, cleanup.Token);
                    await docker.Containers.RemoveContainerAsync(runtimeId,
                        new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, cleanup.Token);
                }
                catch (DockerContainerNotFoundException) { }
                catch (Exception) { cleanupConfirmed = false; }
            }
            // An unconfirmed orphan may still hold source credentials or execute tools.
            // Keep the singleton closed until an operator cleans up and restarts the agent.
            if (cleanupConfirmed && gated) gate.Release();
        }
    }

    private async Task ValidateSourceAsync(ContainerInspectResponse source, Guid companyId, CancellationToken ct)
    {
        var labels = source.Config.Labels;
        if (!HasLabel(labels, "pitr.managed", "true") ||
            !HasLabel(labels, "pitr.company-id", companyId.ToString("D")))
            throw new MongoRejected("source_not_authorized");
        if (!source.State.Running || source.State.Paused || source.State.Restarting ||
            labels.Keys.Any(k => k.StartsWith("com.docker.swarm.") || k.StartsWith("io.kubernetes.")) ||
            source.HostConfig.NetworkMode is "host" or "none" || source.HostConfig.NetworkMode.StartsWith("container:") ||
            source.HostConfig.Privileged || (source.HostConfig.Tmpfs?.Count > 0 && !(source.HostConfig.Tmpfs.Count == 1 && source.HostConfig.Tmpfs.TryGetValue("/run/engine-provisioning", out var bootstrapOptions) && bootstrapOptions == "rw,noexec,nosuid,size=1m,mode=0700")) ||
            source.Mounts.Count(m => m.Destination == "/data/db") != 1 ||
            source.Mounts.Any(m => m.Destination is not ("/data/db" or "/data/configdb")))
            throw new MongoRejected("unsupported_source_layout");
        var image = await docker.Images.InspectImageAsync(source.Image, ct);
        if (image.RepoTags?.Any(t => Regex.IsMatch(t, "^(mongo|docker.io/library/mongo):8\\.(?:0|2)(\\.[0-9]+)?$")) != true ||
            image.RepoDigests?.Any(d => Regex.IsMatch(d, "^(mongo|docker.io/library/mongo)@sha256:[a-f0-9]{64}$")) != true)
            throw new MongoRejected("official_mongo_80_image_required");
        foreach (var mount in source.Mounts)
        {
            if (mount.Type != "volume" || !mount.RW || !SafeName(mount.Name))
                throw new MongoRejected("local_named_datadir_required");
            var volume = await docker.Volumes.InspectAsync(mount.Name, ct);
            if (volume.Driver != "local" || volume.Options?.Count > 0 || volume.Mountpoint != mount.Source)
                throw new MongoRejected("local_named_datadir_required");
            // /data/db defines the persisted data set and must be an explicitly declared named volume;
            // /data/configdb is an internal anonymous volume created by the official image itself.
            if (mount.Destination == "/data/db")
            {
                var mounts = source.HostConfig.Mounts?.Where(m => m.Target == mount.Destination).ToArray() ?? [];
                var binds = source.HostConfig.Binds?.Select(b => b.Split(':')).Where(b => b.Length >= 2 && b[1] == mount.Destination).ToArray() ?? [];
                if (mounts.Length + binds.Length != 1 ||
                    mounts.Length == 1 && (mounts[0].Type != "volume" || mounts[0].Source != mount.Name || mounts[0].ReadOnly) ||
                    binds.Length == 1 && (binds[0][0] != mount.Name || binds[0].Length > 3 || binds[0].Length == 3 && binds[0][2] != "rw"))
                    throw new MongoRejected("explicit_datadir_volume_required");
            }
        }
    }

    private static string CollectorName(Guid company, Guid collection) => $"pitr-mongo-collector-{company:N}-{collection:N}";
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
    private sealed class MongoRejected(string code) : Exception { public string Code { get; } = code; }
    private sealed class MongoAttachCredentials : Credentials
    {
        public override bool IsTlsCredentials() => false;
        public override HttpMessageHandler GetHandler(HttpMessageHandler innerHandler) => new MongoUpgradeHandler(innerHandler);
    }
    private sealed class MongoUpgradeHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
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

internal sealed record MongoEnvelope(
    [property: JsonRequired] Guid CompanyId,
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired] JsonElement Parameters);
internal abstract record MongoSourceParameters(
    [property: JsonRequired] string SourceContainer,
    [property: JsonRequired] string ReplicaSet,
    [property: JsonRequired] string Username,
    [property: JsonRequired] string Password);
internal sealed record MongoSnapshotParameters(string SourceContainer, string ReplicaSet, string Username, string Password)
    : MongoSourceParameters(SourceContainer, ReplicaSet, Username, Password);
internal sealed record MongoCollectionParameters(string SourceContainer, string ReplicaSet, string Username, string Password,
    [property: JsonRequired] Guid SnapshotId) : MongoSourceParameters(SourceContainer, ReplicaSet, Username, Password);
internal sealed record MongoStopParameters([property: JsonRequired] Guid CollectionId);
internal record MongoVerifyParameters([property: JsonRequired] Guid SnapshotId);
internal sealed record MongoPitrParameters(Guid SnapshotId, [property: JsonRequired] Guid CollectionId,
    string? TargetTimeUtc = null, MongoClusterTime? TargetClusterTime = null) : MongoVerifyParameters(SnapshotId);
// Destination (SourceContainer) = a new, empty managed replica set primary with its own credentials.
internal sealed record MongoIntoParameters(string SourceContainer, string ReplicaSet, string Username, string Password,
    [property: JsonRequired] Guid SnapshotId, Guid? CollectionId, string? TargetTimeUtc,
    [property: JsonRequired] string SourceDatabase, [property: JsonRequired] string TargetDatabase)
    : MongoSourceParameters(SourceContainer, ReplicaSet, Username, Password);
internal sealed record MongoCoverageParameters([property: JsonRequired] Guid CollectionId, [property: JsonRequired] Guid SnapshotId);
internal sealed record MongoClusterTime([property: JsonRequired] uint Seconds, [property: JsonRequired] uint Increment);
internal sealed record MongoStandbyParameters(string SourceContainer, string ReplicaSet, string Username, string Password,
    [property: JsonRequired] string TargetContainer, [property: JsonRequired] string TargetMemberHost,
    [property: JsonRequired] int SecondaryDelaySecs, [property: JsonRequired] bool AllowReplicaSetReconfigure)
    : MongoSourceParameters(SourceContainer, ReplicaSet, Username, Password);
