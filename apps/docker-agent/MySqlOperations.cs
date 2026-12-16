using Docker.DotNet;
using Docker.DotNet.Models;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

// Deliberately independent from discovery, PostgreSQL and the snapshot endpoint.
internal sealed partial class MySqlOperations(IDockerClient docker, IConfiguration config)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private static readonly string[] Operations = ["verify-restore", "restore", "start-log-collection", "stop-log-collection", "restore-pitr", "configure-standby", "promote-standby", "collection-status", "restore-into"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<IResult> ExecuteAsync(string engine, string operation, HttpRequest http, CancellationToken ct)
    {
        var operationId = Guid.Empty;
        IResult Response(int status, string state, object details) => Results.Json(new
        {
            operationId, engine, operation, state, details
        }, statusCode: status);

        Guid companyId;
        var snapshotId = Guid.Empty;
        JsonElement parameters;
        try
        {
            if (engine is not ("mysql" or "mariadb") || !Operations.Contains(operation) ||
                !http.HasJsonContentType() || http.ContentLength > 32 * 1024)
                return Response(400, "rejected", new { code = "invalid_request" });
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            using var body = new MemoryStream();
            var bytes = new byte[4096];
            try
            {
                int count;
                while ((count = await http.Body.ReadAsync(bytes, deadline.Token)) > 0)
                {
                    if (body.Length + count > 32 * 1024)
                        return Response(400, "rejected", new { code = "invalid_request" });
                    body.Write(bytes, 0, count);
                }
                using var doc = JsonDocument.Parse(body.GetBuffer().AsMemory(0, (int)body.Length), new JsonDocumentOptions { MaxDepth = 8 });
                var root = doc.RootElement;
                if (!Fields(root, "companyId", "operationId", "parameters") ||
                    !Uuid(root, "companyId", out companyId) || !Uuid(root, "operationId", out operationId))
                    return Response(400, "rejected", new { code = "invalid_request" });
                parameters = root.GetProperty("parameters").Clone();
                if (parameters.ValueKind != JsonValueKind.Object ||
                    parameters.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != parameters.EnumerateObject().Count())
                    return Response(400, "rejected", new { code = "invalid_parameters" });
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
                CryptographicOperations.ZeroMemory(body.GetBuffer());
            }
            if (operation != "stop-log-collection" &&
                (!bool.TryParse(config["MULTI_ENGINE_OPERATIONS_ENABLED"], out var enabled) || !enabled))
                return Response(503, "disabled", new { code = "multi_engine_operations_disabled" });
            var valid = operation switch
            {
                "verify-restore" => Fields(parameters, "snapshotId", "username", "password"),
                "restore" => Fields(parameters, "snapshotId", "username", "password", "keepTarget") && Boolean(parameters, "keepTarget"),
                "start-log-collection" => Fields(parameters, "snapshotId", "sourceContainer", "username", "password") && Reference(parameters, "sourceContainer"),
                "stop-log-collection" => Fields(parameters, "collectionId") && Uuid(parameters, "collectionId", out _),
                "restore-pitr" => Fields(parameters, "snapshotId", "collectionId", "targetTimeUtc", "username", "password", "keepTarget") &&
                    Uuid(parameters, "collectionId", out _) && Boolean(parameters, "keepTarget") && Utc(parameters, "targetTimeUtc"),
                "configure-standby" => Fields(parameters, "snapshotId", "sourceContainer", "username", "password", "replicationUser", "replicationPassword", "delaySeconds", "allowSourceNetworkAttachment") &&
                    Reference(parameters, "sourceContainer") && Credential(parameters, "replicationUser", 256) && Credential(parameters, "replicationPassword", engine == "mysql" ? 32 : 96) &&
                    System.Text.Encoding.UTF8.GetByteCount(parameters.GetProperty("replicationPassword").GetString()!) <= (engine == "mysql" ? 32 : 96) &&
                    parameters.GetProperty("delaySeconds").TryGetInt32(out var delay) && delay is >= 1 and <= 86400 && parameters.GetProperty("allowSourceNetworkAttachment").ValueKind == JsonValueKind.True,
                "promote-standby" => Fields(parameters, "targetContainer", "username", "password", "catchUp", "allowDataLoss") && Reference(parameters, "targetContainer") && Boolean(parameters, "catchUp") && Boolean(parameters, "allowDataLoss"),
                "collection-status" => Fields(parameters, "collectionId", "snapshotId") && Uuid(parameters, "collectionId", out _),
                // Destination = a new, empty managed database; source credentials read the isolated restored copy.
                "restore-into" => Fields(parameters, "snapshotId", "username", "password", "collectionId", "targetTimeUtc", "destinationContainer",
                        "destinationUsername", "destinationPassword", "sourceDatabase", "destinationDatabase") &&
                    Reference(parameters, "destinationContainer") && Credential(parameters, "destinationUsername", 256) && Credential(parameters, "destinationPassword", 4096) &&
                    DatabaseName(parameters, "sourceDatabase") && DatabaseName(parameters, "destinationDatabase") &&
                    (parameters.GetProperty("collectionId").ValueKind == JsonValueKind.Null) == (parameters.GetProperty("targetTimeUtc").ValueKind == JsonValueKind.Null) &&
                    (parameters.GetProperty("collectionId").ValueKind == JsonValueKind.Null || Uuid(parameters, "collectionId", out _) && Utc(parameters, "targetTimeUtc")),
                _ => false
            };
            if (!valid || (operation is not ("stop-log-collection" or "promote-standby") && !Uuid(parameters, "snapshotId", out snapshotId)) ||
                (operation is not ("stop-log-collection" or "collection-status") && (!Credential(parameters, "username", 256) || !Credential(parameters, "password", 4096))))
                return Response(400, "rejected", new { code = "invalid_parameters" });
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or IOException or OperationCanceledException)
        {
            return Response(400, "rejected", new { code = "invalid_request" });
        }

        if (operation == "collection-status")
            return await CoverageAsync(engine, companyId, operationId, snapshotId, parameters, ct);
        if (operation is "start-log-collection" or "stop-log-collection" or "promote-standby")
            return await ExecuteManagedAsync(engine, operation, companyId, operationId, snapshotId, parameters, ct);
        if (!gate.Wait(0)) return Response(409, "rejected", new { code = "operations_busy" });
        var keep = operation == "configure-standby" || operation is "restore" or "restore-pitr" && parameters.GetProperty("keepTarget").GetBoolean();
        var into = operation == "restore-into";
        var isPitr = operation == "restore-pitr" || into && parameters.GetProperty("collectionId").ValueKind == JsonValueKind.String;
        string? transferVolume = null;
        string? targetId = null, volume = null;
        string? standbyNetwork = null, networkSource = null;
        var runtimes = new List<string>();
        var retain = false;
        IResult result;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(60));
        var token = timeout.Token;
        try
        {
            var storage = config["DUNCKOPS_LOCAL_BACKUP_VOLUME"] ?? "dunckops-local-backups";
            if (!Regex.IsMatch(storage, "^[a-zA-Z0-9][a-zA-Z0-9_.-]{1,254}$")) throw new OperationFailure("storage_invalid", 503);
            var backup = await docker.Volumes.InspectAsync(storage, token);
            if (backup.Driver != "local" || backup.Options?.Count > 0) throw new OperationFailure("storage_invalid", 503);
            var runtimeName = config[engine == "mysql" ? "MYSQL_OPERATIONS_RUNTIME_IMAGE" : "MARIADB_OPERATIONS_RUNTIME_IMAGE"]
                ?? $"dunckops-{engine}-operations-runtime:development";
            var serverName = config[engine == "mysql" ? "MYSQL_RESTORE_SERVER_IMAGE" : "MARIADB_RESTORE_SERVER_IMAGE"]
                ?? (engine == "mysql" ? "mysql:8.4.11" : "mariadb:11.4.13");
            var runtime = await RuntimeImageCache.EnsureAsync(docker, config, runtimeName, token);
            var server = await RuntimeImageCache.EnsureAsync(docker, config, serverName, token);
            if (!ImageId(runtime.ID) || !ImageId(server.ID) ||
                runtime.Config?.Volumes?.Keys.Any(p => p is not ("/var/lib/mysql" or "/backup" or "/backups")) == true ||
                server.Config?.Volumes?.Keys.Any(p => p != "/var/lib/mysql") == true)
                throw new OperationFailure("image_invalid", 503);

            var inspected = await Runtime("inspect", "none", null, false, new
            {
                companyId, operationId, snapshotId, mode = "inspect"
            });
            if (!Fields(inspected, "manifestSha256", "serverVersion", "sourceContainerId") ||
                !Regex.IsMatch(inspected.GetProperty("manifestSha256").GetString() ?? "", "^[a-f0-9]{64}$") ||
                !Regex.IsMatch(inspected.GetProperty("sourceContainerId").GetString() ?? "", "^[a-f0-9]{64}$"))
                throw new OperationFailure("snapshot_response_invalid", 502);
            var manifestHash = inspected.GetProperty("manifestSha256").GetString()!;
            var source = await docker.Containers.InspectContainerAsync(inspected.GetProperty("sourceContainerId").GetString(), token);
            if (source.Config?.Labels is not { } labels ||
                !labels.TryGetValue("pitr.managed", out var managed) || managed != "true" ||
                !labels.TryGetValue("pitr.company-id", out var company) || company != companyId.ToString("D"))
                throw new OperationFailure("source_unauthorized", 403);
            JsonElement? pitr = null, standby = null;
            if (isPitr)
                pitr = (await RunManagedRuntimeAsync(runtime.ID, storage, OwnedLabels("runtime"), "none", new
                {
                    companyId, operationId, snapshotId, mode = "pitr-plan", manifestSha256 = manifestHash,
                    collectionId = parameters.GetProperty("collectionId").GetString(), targetTimeUtc = parameters.GetProperty("targetTimeUtc").GetString()
                }, false, false, runtimes, token)).Details;
            if (operation == "configure-standby")
            {
                var requestedSource = await docker.Containers.InspectContainerAsync(parameters.GetProperty("sourceContainer").GetString(), token);
                if (requestedSource.ID != source.ID || source.State.Running != true || source.State.Paused || source.State.Restarting ||
                    source.HostConfig.NetworkMode.StartsWith("container:") || source.HostConfig.NetworkMode == "host")
                    throw new OperationFailure("source_unauthorized", 403);
                await RunManagedRuntimeAsync(runtime.ID, storage, OwnedLabels("runtime"), "container:" + source.ID, new
                {
                    companyId, operationId, snapshotId, mode = "source-probe", manifestSha256 = manifestHash,
                    username = parameters.GetProperty("username").GetString(), password = parameters.GetProperty("password").GetString()
                }, false, false, runtimes, token);
                var networkName = "pitr-mysql-standby-" + operationId.ToString("N");
                try
                {
                    await docker.Networks.InspectNetworkAsync(networkName, token);
                    throw new OperationFailure("standby_network_exists", 409);
                }
                catch (DockerApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { }
                standbyNetwork = networkName;
                networkSource = source.ID;
                var network = await docker.Networks.CreateNetworkAsync(new NetworksCreateParameters
                {
                    Name = networkName, Driver = "bridge", Internal = true,
                    Labels = OwnedLabels("standby-network")
                }, token);
                standbyNetwork = network.ID;
                await docker.Networks.ConnectNetworkAsync(standbyNetwork, new NetworkConnectParameters
                {
                    Container = source.ID, EndpointConfig = new EndpointSettings { Aliases = ["origin"] }
                }, token);
            }

            // Docker's create-volume API reuses existing names: preflight and random identity are mandatory.
            volume = "pitr-mysql-target-" + Guid.NewGuid().ToString("N");
            try
            {
                await docker.Volumes.InspectAsync(volume, token);
                volume = null;
                throw new OperationFailure("target_exists", 409);
            }
            catch (DockerApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { }
            await docker.Volumes.CreateAsync(new VolumesCreateParameters { Name = volume, Driver = "local", Labels = OwnedLabels("target") }, token);
            var ownedVolume = await docker.Volumes.InspectAsync(volume, token);
            if (ownedVolume.Driver != "local" || ownedVolume.Options?.Count > 0 || !Owned(ownedVolume.Labels, "target"))
                throw new OperationFailure("target_ownership_invalid", 409);
            var copied = await Runtime("copy", "none", volume, false, new
            {
                companyId, operationId, snapshotId, mode = "copy", manifestSha256 = manifestHash
            });
            if (!Fields(copied, "manifestSha256", "serverVersion") || copied.GetProperty("manifestSha256").GetString() != manifestHash)
                throw new OperationFailure("copy_response_invalid", 502);

            // PITR replay needs a writable server; the managed application role cannot toggle read_only. The isolated
            // copy (network none, no ports) therefore replays writable, then is recreated read-only on the same volume
            // before validation, so the validated server is exactly as isolated as a plain restore.
            // Native row-based replay needs BINLOG/SQL_LOG_BIN privileges the application role does not have. The writable
            // isolated copy gets a one-off local account from --init-file (random secret, 127.0.0.1 only), dropped after replay.
            var replayUser = "dunckops_replay";
            var replaySecret = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
            const string replayInit = "/var/lib/mysql/.dunckops-replay-init.sql";
            async Task<string> StartTarget(bool readOnly)
            {
                var name = "pitr-mysql-restore-" + Guid.NewGuid().ToString("N");
                targetId = name;
                var command = new List<string>
                {
                    "--no-defaults", "--datadir=/var/lib/mysql", "--socket=/tmp/mysql.sock",
                    "--pid-file=/tmp/mysql.pid", operation == "configure-standby" ? "--bind-address=0.0.0.0" : "--bind-address=127.0.0.1", "--skip-log-bin",
                    "--event-scheduler=OFF", readOnly ? "--read-only=ON" : "--read-only=OFF", "--skip-name-resolve"
                };
                command.Add(engine == "mysql" ? "--skip-replica-start" : "--skip-slave-start");
                if (engine == "mysql") command.AddRange([readOnly ? "--super-read-only=ON" : "--super-read-only=OFF", "--persisted-globals-load=OFF", "--mysqlx=OFF"]);
                if (operation == "configure-standby") command.AddRange(["--server-id=" + ((uint)(Guid.NewGuid().GetHashCode() & int.MaxValue) + 1), "--relay-log=/var/lib/mysql/standby-relay", "--relay-log-index=/var/lib/mysql/standby-relay.index"]);
                if (!readOnly) command.Add("--init-file=" + replayInit);
                var created = await docker.Containers.CreateContainerAsync(new CreateContainerParameters
                {
                    Name = name, Image = server.ID, User = "999:999",
                    Entrypoint = [engine == "mysql" ? "mysqld" : "mariadbd"], Cmd = command,
                    Labels = operation == "configure-standby" ? new Dictionary<string, string>(OwnedLabels("target"))
                    {
                        ["pitr.mysql-standby"] = "true", ["pitr.source-container-id"] = source.ID, ["pitr.standby-network-id"] = standbyNetwork!
                    } : OwnedLabels("target"),
                    HostConfig = new HostConfig
                    {
                        NetworkMode = standbyNetwork ?? "none", ReadonlyRootfs = true, CapDrop = ["ALL"],
                        SecurityOpt = ["no-new-privileges:true"], PidsLimit = 512,
                        LogConfig = new LogConfig { Type = "none" },
                        Tmpfs = new Dictionary<string, string> { ["/tmp"] = "rw,noexec,nosuid,size=256m,mode=1777", ["/run/mysqld"] = "rw,noexec,nosuid,size=16m,mode=1777" },
                        Mounts = [new Mount { Type = "volume", Source = volume, Target = "/var/lib/mysql", VolumeOptions = new VolumeOptions { NoCopy = true } }]
                    }
                }, token);
                targetId = created.ID;
                if (!readOnly)
                {
                    var sql = $"CREATE USER IF NOT EXISTS '{replayUser}'@'127.0.0.1' IDENTIFIED BY '{replaySecret}';\n" +
                        $"GRANT ALL PRIVILEGES ON *.* TO '{replayUser}'@'127.0.0.1';\n";
                    using var archive = new MemoryStream();
                    using (var writer = new System.Formats.Tar.TarWriter(archive, System.Formats.Tar.TarEntryFormat.Pax, leaveOpen: true))
                    {
                        var entry = new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, ".dunckops-replay-init.sql")
                        {
                            Uid = 999, Gid = 999, Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
                            DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(sql))
                        };
                        writer.WriteEntry(entry);
                    }
                    archive.Position = 0;
                    await docker.Containers.ExtractArchiveToContainerAsync(created.ID, new ContainerPathStatParameters { Path = "/var/lib/mysql" }, archive, token);
                }
                if (!await docker.Containers.StartContainerAsync(created.ID, new ContainerStartParameters(), token))
                    throw new OperationFailure("target_start_failed", 422);
                return created.ID;
            }
            await StartTarget(!isPitr);
            if (isPitr)
            {
                pitr = (await RunManagedRuntimeAsync(runtime.ID, storage, OwnedLabels("runtime"), "container:" + targetId, new
                {
                    companyId, operationId, snapshotId, mode = "replay", manifestSha256 = manifestHash,
                    collectionId = parameters.GetProperty("collectionId").GetString(), targetTimeUtc = parameters.GetProperty("targetTimeUtc").GetString(),
                    planHeadSha256 = pitr!.Value.GetProperty("planHeadSha256").GetString(), planSequence = pitr.Value.GetProperty("planSequence").GetInt32(),
                    username = replayUser, password = replaySecret
                }, true, false, runtimes, token)).Details;
                // Clean shutdown flushes InnoDB before the read-only server opens the same datadir.
                await docker.Containers.StopContainerAsync(targetId, new ContainerStopParameters { WaitBeforeKillSeconds = 60 }, token);
                if (!await Remove(targetId!, companyId, operationId, engine, token)) throw new OperationFailure("target_cleanup_failed", 502);
                await StartTarget(true);
                var exec = await docker.Exec.ExecCreateContainerAsync(targetId, new ContainerExecCreateParameters
                {
                    User = "999:999", Cmd = ["rm", "-f", replayInit], AttachStdout = false, AttachStderr = false
                }, token);
                await docker.Exec.StartContainerExecAsync(exec.ID, token);
            }
            var validation = await Runtime("validate", "container:" + targetId, null, true, new
            {
                companyId, operationId, snapshotId, mode = "validate", manifestSha256 = manifestHash,
                username = parameters.GetProperty("username").GetString(), password = parameters.GetProperty("password").GetString(),
                targetContainerId = targetId, targetVolume = volume, runtimeImageId = runtime.ID, serverImageId = server.ID
            });
            if (!Fields(validation, "schemaVersion", "companyId", "operationId", "snapshotId", "engine", "scope",
                "manifestSha256", "checkpoint", "binlog", "validatedAtUtc", "targetContainerId", "targetVolume",
                "runtimeImageId", "serverImageId", "serverVersion", "authenticatedConnectivity", "tlsEncrypted",
                "readOnly", "applicationTableCount", "dataIntegrityCertified") ||
                validation.GetProperty("companyId").GetString() != companyId.ToString("D") ||
                validation.GetProperty("operationId").GetString() != operationId.ToString("D") ||
                validation.GetProperty("snapshotId").GetString() != snapshotId.ToString("D") ||
                validation.GetProperty("manifestSha256").GetString() != manifestHash ||
                validation.GetProperty("authenticatedConnectivity").ValueKind != JsonValueKind.True)
                throw new OperationFailure("validation_response_invalid", 502);
            var targetInspection = await docker.Containers.InspectContainerAsync(targetId, token);
            if (!Owned(targetInspection.Config.Labels, "target") || targetInspection.State.Running != true ||
                targetInspection.HostConfig.NetworkMode != (standbyNetwork ?? "none") || targetInspection.HostConfig.PortBindings?.Count > 0)
                throw new OperationFailure("target_isolation_invalid", 422);
            if (operation == "configure-standby")
                standby = (await RunManagedRuntimeAsync(runtime.ID, storage, OwnedLabels("runtime"), "container:" + targetId, new
                {
                    companyId, operationId, snapshotId, mode = "standby-configure", manifestSha256 = manifestHash,
                    sourceContainerId = source.ID, targetContainerId = targetId, delaySeconds = parameters.GetProperty("delaySeconds").GetInt32(),
                    username = parameters.GetProperty("username").GetString(), password = parameters.GetProperty("password").GetString(),
                    replicationUser = parameters.GetProperty("replicationUser").GetString(), replicationPassword = parameters.GetProperty("replicationPassword").GetString()
                }, true, false, runtimes, token)).Details;
            if (into)
            {
                // The isolated copy is verified; move one database logically into the destination and prove equality.
                var destination = await docker.Containers.InspectContainerAsync(parameters.GetProperty("destinationContainer").GetString(), token);
                if (destination.ID == source.ID || destination.State.Running != true || destination.Config?.Labels is not { } destinationLabels ||
                    !destinationLabels.TryGetValue("pitr.managed", out var destinationManaged) || destinationManaged != "true" ||
                    !destinationLabels.TryGetValue("pitr.company-id", out var destinationCompany) || destinationCompany != companyId.ToString("D") ||
                    destination.HostConfig.NetworkMode.StartsWith("container:") || destination.HostConfig.NetworkMode == "host")
                    throw new OperationFailure("destination_unauthorized", 403);
                transferVolume = "pitr-mysql-transfer-" + Guid.NewGuid().ToString("N");
                await docker.Volumes.CreateAsync(new VolumesCreateParameters { Name = transferVolume, Driver = "local", Labels = OwnedLabels("transfer") }, token);
                var exported = await Runtime("export", "container:" + targetId, null, false, new
                {
                    companyId, operationId, snapshotId, mode = "export", manifestSha256 = manifestHash,
                    username = parameters.GetProperty("username").GetString(), password = parameters.GetProperty("password").GetString(),
                    database = parameters.GetProperty("sourceDatabase").GetString()
                }, transferVolume, true);
                var imported = await Runtime("import", "container:" + destination.ID, null, false, new
                {
                    companyId, operationId, snapshotId, mode = "import", manifestSha256 = manifestHash,
                    username = parameters.GetProperty("destinationUsername").GetString(), password = parameters.GetProperty("destinationPassword").GetString(),
                    database = parameters.GetProperty("destinationDatabase").GetString(), expectedSha256 = exported.GetProperty("sha256").GetString()
                }, transferVolume, false);
                if (exported.GetProperty("dataset").GetRawText() != imported.GetProperty("dataset").GetRawText())
                    throw new OperationFailure("restore_target_mismatch", 422);
                result = Response(200, "completed", new
                {
                    schemaVersion = 1, operationId, snapshotId, manifestSha256 = manifestHash,
                    sourceDatabase = parameters.GetProperty("sourceDatabase").GetString(), targetDatabase = parameters.GetProperty("destinationDatabase").GetString(),
                    targetBoundary = isPitr ? "exclusive-instant" : "snapshot",
                    collectionId = isPitr ? parameters.GetProperty("collectionId").GetString() : null,
                    targetTimeUtc = isPitr ? parameters.GetProperty("targetTimeUtc").GetString() : null,
                    restoredDataset = exported.GetProperty("dataset"), targetDataset = imported.GetProperty("dataset"),
                    validatedAtUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ")
                });
            }
            else
            {
            retain = keep;
            result = Response(200, operation == "configure-standby" ? "standby" : "validated", new
            {
                snapshotId, scope = "instance", manifestSha256 = manifestHash,
                validationReport = $"mysql-operations/{companyId:N}/{operationId:N}/validation.json",
                targetRetained = keep, targetContainerId = keep ? targetId : null, targetVolume = keep ? volume : null,
                networkMode = standbyNetwork ?? "none", readOnly = true, validation, pitr, standby
            });
            }

            Dictionary<string, string> OwnedLabels(string kind) => new()
            {
                ["pitr.mysql-operations"] = kind, ["pitr.company-id"] = companyId.ToString("D"),
                ["pitr.operation-id"] = operationId.ToString("D"), ["pitr.engine"] = engine,
                ["pitr.snapshot-id"] = snapshotId.ToString("D"), ["pitr.managed"] = "true"
            };
            bool Owned(IDictionary<string, string>? value, string kind) => value is not null &&
                OwnedLabels(kind).All(pair => value.TryGetValue(pair.Key, out var text) && text == pair.Value);

            async Task<JsonElement> Runtime(string mode, string network, string? targetVolume, bool writableBackup, object payload,
                string? transfer = null, bool transferWritable = false)
            {
                var name = "pitr-mysql-operations-" + Guid.NewGuid().ToString("N");
                runtimes.Add(name);
                var mounts = new List<Mount>
                {
                    new() { Type = "volume", Source = storage, Target = "/backups", ReadOnly = !writableBackup, VolumeOptions = new VolumeOptions { NoCopy = true } }
                };
                if (targetVolume is not null) mounts.Add(new Mount { Type = "volume", Source = targetVolume, Target = "/restore", VolumeOptions = new VolumeOptions { NoCopy = true } });
                if (transfer is not null) mounts.Add(new Mount { Type = "volume", Source = transfer, Target = "/transfer", ReadOnly = !transferWritable, VolumeOptions = new VolumeOptions { NoCopy = true } });
                var created = await docker.Containers.CreateContainerAsync(new CreateContainerParameters
                {
                    Name = name, Image = runtime.ID, User = "0:0", OpenStdin = true, StdinOnce = true,
                    AttachStdin = true, AttachStdout = true, AttachStderr = true, Labels = OwnedLabels("runtime"),
                    HostConfig = new HostConfig
                    {
                        NetworkMode = network, ReadonlyRootfs = true, CapDrop = ["ALL"],
                        CapAdd = ["DAC_READ_SEARCH", "DAC_OVERRIDE", "CHOWN", "FOWNER"],
                        SecurityOpt = ["no-new-privileges:true"], PidsLimit = 256,
                        LogConfig = new LogConfig { Type = "none" }, Mounts = mounts,
                        Tmpfs = new Dictionary<string, string>
                        {
                            ["/run/physical-snapshot"] = "rw,noexec,nosuid,size=16m,mode=0700",
                            ["/tmp"] = "rw,noexec,nosuid,size=64m,mode=1777",
                            ["/backup"] = "rw,noexec,nosuid,size=16m,mode=0700",
                            ["/var/lib/mysql"] = "rw,noexec,nosuid,size=16m,mode=0700"
                        }
                    }
                }, token);
                using var transport = new DockerClientConfiguration(docker.Configuration.EndpointBaseUri,
                    credentials: new AttachTransport(), defaultHttpRequestHeaders: new Dictionary<string, string> { ["Connection"] = "Upgrade", ["Upgrade"] = "tcp" });
                using var client = transport.CreateClient();
                using var output = await client.Containers.AttachContainerAsync(created.ID, false,
                    new ContainerAttachParameters { Stream = true, Stdout = true, Stderr = true, Logs = "0" }, token);
                using (var input = await client.Containers.AttachContainerAsync(created.ID, false,
                    new ContainerAttachParameters { Stream = true, Stdin = true, Logs = "0" }, token))
                {
                    if (!await docker.Containers.StartContainerAsync(created.ID, new ContainerStartParameters(), token))
                        throw new OperationFailure("runtime_start_failed", 502);
                    var data = JsonSerializer.SerializeToUtf8Bytes(payload, Json);
                    try
                    {
                        await input.WriteAsync(data, 0, data.Length, token);
                        await input.WriteAsync(new byte[] { 10 }, 0, 1, token);
                        input.CloseWrite();
                    }
                    finally { CryptographicOperations.ZeroMemory(data); }
                }
                using var content = new MemoryStream();
                using var diagnostics = new MemoryStream();
                var chunk = new byte[8192];
                var total = 0;
                while (true)
                {
                    var read = await output.ReadOutputAsync(chunk, 0, chunk.Length, token);
                    if (read.EOF) break;
                    total += read.Count;
                    if (total > 8 * 1024 * 1024) throw new OperationFailure("runtime_output_limit", 502);
                    if (read.Target == MultiplexedStream.TargetStream.StandardOut) content.Write(chunk, 0, read.Count);
                    else if (diagnostics.Length + read.Count <= 4096) diagnostics.Write(chunk, 0, read.Count);
                    // Only fixed runtime codes are accepted below. Native diagnostics never leave the agent.
                }
                var exited = await docker.Containers.WaitContainerAsync(created.ID, token);
                if (exited.StatusCode != 0)
                {
                    var code = "rejected";
                    try
                    {
                        using var error = JsonDocument.Parse(diagnostics.GetBuffer().AsMemory(0, (int)diagnostics.Length));
                        if (Fields(error.RootElement, "code") && error.RootElement.GetProperty("code").GetString() is { } diagnosticCode
                            && Regex.IsMatch(diagnosticCode, "^[a-zA-Z0-9_]{1,80}$"))
                            Console.Error.WriteLine($"[mysql-operations-runtime] engine={engine} mode={mode} operationId={operationId} code={diagnosticCode}");
                        if (Fields(error.RootElement, "code") && error.RootElement.GetProperty("code").GetString() is
                            "restored_sql_unavailable" or "restored_version_mismatch" or "tls_required" or "isolation_invalid" or
                            "replication_running" or "artifact_hash_mismatch" or "server_version_mismatch" or "copy_back_failed" or
                            "target_not_empty" or "manifest_changed" or "snapshot_identity_invalid" or "missing_artifact" or "unexpected_artifact" or
                            "export_failed" or "import_failed" or "destination_not_empty" or "source_database_missing" or "transfer_hash_mismatch" or
                            "sql_session_unavailable" or "target_not_covered_by_sealed_transactions" or "target_before_snapshot")
                            code = error.RootElement.GetProperty("code").GetString()!;
                    }
                    catch (JsonException) { }
                    throw new OperationFailure("runtime_" + mode + "_" + code, 422);
                }
                using var document = JsonDocument.Parse(content.GetBuffer().AsMemory(0, (int)content.Length));
                return document.RootElement.Clone();
            }
        }
        catch (OperationFailure ex)
        {
            Console.Error.WriteLine($"[mysql-operations] engine={engine} operation={operation} operationId={operationId} code={ex.Code}");
            result = Response(ex.Status, "rejected", new { code = ex.Code });
        }
        catch (OperationCanceledException) { result = Response(504, "failed", new { code = "operation_timeout" }); }
        catch (DockerImageNotFoundException) { result = Response(503, "disabled", new { code = "image_unavailable" }); }
        catch (DockerContainerNotFoundException) { result = Response(403, "rejected", new { code = "source_unavailable" }); }
        catch (Exception) { result = Response(502, "failed", new { code = "operation_failed" }); }

        var cleaned = true;
        using (var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(90)))
        {
            foreach (var id in runtimes.AsEnumerable().Reverse()) cleaned &= await Remove(id, companyId, operationId, engine, cleanup.Token);
            if (!retain)
            {
                if (targetId is not null) cleaned &= await Remove(targetId, companyId, operationId, engine, cleanup.Token);
                if (standbyNetwork is not null)
                {
                    try
                    {
                        var network = await docker.Networks.InspectNetworkAsync(standbyNetwork, cleanup.Token);
                        if (Label(network.Labels, "pitr.mysql-operations") != "standby-network" ||
                            Label(network.Labels, "pitr.company-id") != companyId.ToString("D") || Label(network.Labels, "pitr.operation-id") != operationId.ToString("D") ||
                            Label(network.Labels, "pitr.engine") != engine) throw new OperationFailure("standby_network_ownership_invalid", 409);
                        if (networkSource is not null && network.Containers.ContainsKey(networkSource))
                            await docker.Networks.DisconnectNetworkAsync(standbyNetwork, new NetworkDisconnectParameters { Container = networkSource, Force = true }, cleanup.Token);
                        await docker.Networks.DeleteNetworkAsync(standbyNetwork, cleanup.Token);
                    }
                    catch (DockerApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { }
                    catch (Exception) { cleaned = false; }
                }
                if (transferVolume is not null)
                {
                    try
                    {
                        var owned = await docker.Volumes.InspectAsync(transferVolume, cleanup.Token);
                        if (Label(owned.Labels, "pitr.operation-id") != operationId.ToString("D") || Label(owned.Labels, "pitr.mysql-operations") != "transfer") cleaned = false;
                        else await docker.Volumes.RemoveAsync(transferVolume, false, cleanup.Token);
                    }
                    catch (DockerApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { }
                    catch (Exception) { cleaned = false; }
                }
                if (volume is not null)
                {
                    try
                    {
                        var owned = await docker.Volumes.InspectAsync(volume, cleanup.Token);
                        if (Label(owned.Labels, "pitr.operation-id") != operationId.ToString("D") ||
                            Label(owned.Labels, "pitr.company-id") != companyId.ToString("D") ||
                            Label(owned.Labels, "pitr.mysql-operations") != "target" || Label(owned.Labels, "pitr.engine") != engine) cleaned = false;
                        else await docker.Volumes.RemoveAsync(volume, false, cleanup.Token);
                    }
                    catch (DockerApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { }
                    catch (Exception) { cleaned = false; }
                }
            }
        }
        if (cleaned) gate.Release();
        else return Response(502, "cleanup-required", new { code = "owned_resource_cleanup_incomplete", targetContainerId = targetId, targetVolume = volume, targetRetained = retain, standbyNetworkId = standbyNetwork });
        return result;
    }

    private async Task<bool> Remove(string id, Guid companyId, Guid operationId, string engine, CancellationToken ct)
    {
        try
        {
            var container = await docker.Containers.InspectContainerAsync(id, ct);
            if (Label(container.Config?.Labels, "pitr.mysql-operations") is not ("runtime" or "target" or "collector") ||
                Label(container.Config?.Labels, "pitr.company-id") != companyId.ToString("D") ||
                Label(container.Config?.Labels, "pitr.operation-id") != operationId.ToString("D") ||
                Label(container.Config?.Labels, "pitr.engine") != engine) return false;
            if (container.State.Running)
                await docker.Containers.StopContainerAsync(id, new ContainerStopParameters
                {
                    WaitBeforeKillSeconds = Label(container.Config?.Labels, "pitr.mysql-operations") == "collector" ? 45u : 15u
                }, ct);
            await docker.Containers.RemoveContainerAsync(id, new ContainerRemoveParameters { Force = true, RemoveVolumes = false }, ct);
            return true;
        }
        catch (DockerContainerNotFoundException) { return true; }
        catch (Exception) { return false; }
    }

    private static bool Fields(JsonElement value, params string[] fields) => value.ValueKind == JsonValueKind.Object &&
        value.EnumerateObject().Count() == fields.Length && fields.All(f => value.TryGetProperty(f, out _));
    private static string? Label(IDictionary<string, string>? labels, string key) => labels is not null && labels.TryGetValue(key, out var value) ? value : null;
    private static bool Uuid(JsonElement value, string field, out Guid id)
    {
        id = Guid.Empty;
        return value.GetProperty(field).ValueKind == JsonValueKind.String &&
            Guid.TryParseExact(value.GetProperty(field).GetString(), "D", out id) && id != Guid.Empty && value.GetProperty(field).GetString() == id.ToString("D");
    }
    private static bool Credential(JsonElement value, string field, int limit) => value.GetProperty(field).ValueKind == JsonValueKind.String &&
        value.GetProperty(field).GetString() is { Length: > 0 } text && text.Length <= limit && !text.Any(char.IsControl);
    private static bool Boolean(JsonElement value, string field) => value.GetProperty(field).ValueKind is JsonValueKind.True or JsonValueKind.False;
    private static bool Reference(JsonElement value, string field) => value.GetProperty(field).ValueKind == JsonValueKind.String && Regex.IsMatch(value.GetProperty(field).GetString() ?? "", "^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,127}$");
    private static bool Utc(JsonElement value, string field) => value.GetProperty(field).ValueKind == JsonValueKind.String && value.GetProperty(field).GetString()!.EndsWith('Z') && value.GetProperty(field).TryGetDateTimeOffset(out var time) && time.Offset == TimeSpan.Zero;
    private static bool DatabaseName(JsonElement value, string field) => value.GetProperty(field).ValueKind == JsonValueKind.String &&
        Regex.IsMatch(value.GetProperty(field).GetString() ?? "", "^[a-zA-Z0-9_$-]{1,64}$");
    private static bool ImageId(string? id) => id is not null && Regex.IsMatch(id, "^sha256:[a-f0-9]{64}$");
    private sealed class OperationFailure(string code, int status) : Exception
    {
        public string Code { get; } = code;
        public int Status { get; } = status;
    }
    private sealed class AttachTransport : Credentials
    {
        public override bool IsTlsCredentials() => false;
        public override HttpMessageHandler GetHandler(HttpMessageHandler innerHandler) => new UpgradeResponseHandler(innerHandler);
    }
    private sealed class UpgradeResponseHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = await base.SendAsync(request, ct);
            if (response.StatusCode == System.Net.HttpStatusCode.SwitchingProtocols) response.StatusCode = System.Net.HttpStatusCode.OK;
            return response;
        }
    }
}
