using Docker.DotNet;
using Docker.DotNet.Models;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

internal sealed partial class MySqlOperations
{
    private sealed record RuntimeReply(JsonElement Details, string ContainerId);

    private async Task<RuntimeReply> RunManagedRuntimeAsync(string image, string storage, Dictionary<string, string> labels,
        string network, object payload, bool archiveWriter, bool persistent, List<string> runtimes, CancellationToken token)
    {
        var name = persistent ? "pitr-mysql-collector-" + Guid.Parse(labels["pitr.operation-id"]).ToString("N")
            : "pitr-mysql-operations-" + Guid.NewGuid().ToString("N");
        if (persistent)
        {
            try
            {
                await docker.Containers.InspectContainerAsync(name, token);
                throw new OperationFailure("collection_exists", 409);
            }
            catch (DockerContainerNotFoundException) { }
        }
        var mounts = new List<Mount>
        {
            new() { Type = "volume", Source = storage, Target = "/backups", ReadOnly = true, VolumeOptions = new VolumeOptions { NoCopy = true } }
        };
        if (archiveWriter) mounts.Add(new Mount { Type = "volume", Source = storage, Target = "/archive", VolumeOptions = new VolumeOptions { NoCopy = true } });
        runtimes.Add(name);
        var created = await docker.Containers.CreateContainerAsync(new CreateContainerParameters
        {
            Name = name, Image = image, User = "0:0", OpenStdin = true, StdinOnce = true,
            AttachStdin = true, AttachStdout = true, AttachStderr = true, Labels = labels, StopSignal = "SIGTERM",
            HostConfig = new HostConfig
            {
                NetworkMode = network, ReadonlyRootfs = true, CapDrop = ["ALL"],
                CapAdd = ["DAC_READ_SEARCH", "DAC_OVERRIDE", "CHOWN", "FOWNER"], SecurityOpt = ["no-new-privileges:true"],
                PidsLimit = 256, LogConfig = new LogConfig { Type = "none" }, Mounts = mounts,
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
            if (!await docker.Containers.StartContainerAsync(created.ID, new ContainerStartParameters(), token)) throw new OperationFailure("runtime_start_failed", 502);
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
        var ready = false;
        while (true)
        {
            var read = await output.ReadOutputAsync(chunk, 0, chunk.Length, token);
            if (read.EOF) break;
            total += read.Count;
            if (total > 8 * 1024 * 1024) throw new OperationFailure("runtime_output_limit", 502);
            if (read.Target == MultiplexedStream.TargetStream.StandardOut)
            {
                content.Write(chunk, 0, read.Count);
                if (persistent && chunk.AsSpan(0, read.Count).Contains((byte)10)) { ready = true; break; }
            }
            else if (diagnostics.Length + read.Count <= 4096) diagnostics.Write(chunk, 0, read.Count);
        }
        if (!persistent || !ready)
        {
            var exit = await docker.Containers.WaitContainerAsync(created.ID, token);
            if (exit.StatusCode != 0) throw RuntimeError(diagnostics);
            if (persistent) throw new OperationFailure("collector_not_running", 422);
        }
        using var doc = JsonDocument.Parse(content.GetBuffer().AsMemory(0, (int)content.Length));
        if (persistent)
        {
            var running = await docker.Containers.InspectContainerAsync(created.ID, token);
            if (running.State.Running != true || running.State.Paused || running.State.Restarting) throw new OperationFailure("collector_not_running", 422);
        }
        return new RuntimeReply(doc.RootElement.Clone(), created.ID);
    }

    private static OperationFailure RuntimeError(MemoryStream diagnostics)
    {
        var code = "operations_runtime_rejected";
        try
        {
            using var doc = JsonDocument.Parse(diagnostics.GetBuffer().AsMemory(0, (int)diagnostics.Length));
            if (Fields(doc.RootElement, "code") && doc.RootElement.GetProperty("code").GetString() is { } value &&
                (SafeRuntimeCodes.Contains(value) || Regex.IsMatch(value, "^sql_error_[0-9]{1,5}$"))) code = value;
        }
        catch (JsonException) { }
        return new OperationFailure(code, 422);
    }

    private static readonly HashSet<string> SafeRuntimeCodes =
    [
        "collection_exists", "collection_identity_mismatch", "collection_snapshot_mismatch", "collection_failed", "collector_not_cleanly_stopped",
        "initial_binlog_missing", "row_crc32_required", "compressed_binlog_unsupported", "mysql_gtid_mode_unsupported", "native_stream_start_failed",
        "binlog_gap", "binlog_gap_or_purged", "sealed_hash_mismatch", "binlog_not_closed_crc32", "binlog_position_or_identity", "binlog_checksum_failed",
        "sealed_size_mismatch", "native_decoder_failed", "sealed_download_failed", "source_identity_changed", "source_version_changed", "native_stream_disconnected",
        "index_gap", "index_hash_chain_invalid", "target_before_snapshot", "target_not_covered_by_sealed_transactions", "mariadb_second_resolution_required",
        "pitr_plan_changed", "snapshot_position_not_boundary", "nonmonotonic_commit_time", "unsupported_binlog_event", "ddl_or_statement_unsupported",
        "nontransactional_group", "incomplete_transaction", "native_replay_failed", "non_innodb_replay_unsupported", "sql_session_failed", "sql_session_unavailable",
        "source_not_network_reachable", "replication_start_failed", "replica_configuration_unverified", "duplicate_server_id", "not_owned_active_standby",
        "catch_up_timeout", "data_loss_consent_required", "promotion_unverified", "tls_required", "source_snapshot_mismatch", "unsealed_or_incomplete_binlog",
        "replication_source_schema_failed", "replication_status_schema_failed", "replication_change_schema_failed", "replication_report_schema_failed",
        "replication_status_shape_invalid", "multiple_replication_channels_unsupported", "standby_not_fresh_or_invalid_delay",
        "initial_binlog_epoch_changed", "source_log_changed_during_capture", "binlog_epoch_missing", "chain_limit", "native_process_cleanup_failed",
        "invalid_schema", "duplicate_field", "invalid_uuid", "collection_operation_mismatch", "invalid_binary_logs", "binary_logs_missing",
        "encrypted_binlog_unsupported", "invalid_server_id", "operations_runtime_KeyError", "operations_runtime_ValueError", "operations_runtime_TypeError",
        "operations_runtime_OSError", "operations_runtime_FileNotFoundError", "operations_runtime_FileExistsError", "operations_runtime_failed"
    ];

    // Read-only chain coverage (running or stopped collector). Does not take the operations gate.
    private async Task<bool> CollectorRunningAsync(string name, CancellationToken ct)
    {
        try { return (await docker.Containers.InspectContainerAsync(name, ct)).State.Running; }
        catch (DockerContainerNotFoundException) { return false; }
    }

    private async Task<IResult> CoverageAsync(string engine, Guid companyId, Guid operationId, Guid snapshotId, JsonElement parameters, CancellationToken ct)
    {
        var operation = "collection-status";
        IResult Response(int status, string state, object details) => Results.Json(new { operationId, engine, operation, state, details }, statusCode: status);
        var runtimes = new List<string>();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        var token = deadline.Token;
        var collectionId = Guid.Parse(parameters.GetProperty("collectionId").GetString()!);
        try
        {
            var storage = config["DUNCKOPS_LOCAL_BACKUP_VOLUME"] ?? "dunckops-local-backups";
            if (!Regex.IsMatch(storage, "^[a-zA-Z0-9][a-zA-Z0-9_.-]{1,254}$")) throw new OperationFailure("storage_invalid", 503);
            var imageName = config[engine == "mysql" ? "MYSQL_OPERATIONS_RUNTIME_IMAGE" : "MARIADB_OPERATIONS_RUNTIME_IMAGE"] ?? $"dunckops-{engine}-operations-runtime:development";
            var image = await RuntimeImageCache.EnsureAsync(docker, config, imageName, token);
            if (!ImageId(image.ID)) throw new OperationFailure("image_invalid", 503);
            var labels = new Dictionary<string, string>
            {
                ["pitr.mysql-operations"] = "runtime", ["pitr.company-id"] = companyId.ToString("D"),
                ["pitr.operation-id"] = operationId.ToString("D"), ["pitr.engine"] = engine,
                ["pitr.snapshot-id"] = snapshotId.ToString("D"), ["pitr.managed"] = "true"
            };
            var reply = await RunManagedRuntimeAsync(image.ID, storage, labels, "none",
                new { companyId, operationId, snapshotId, collectionId, mode = "coverage" }, false, false, runtimes, token);
            var d = reply.Details;
            // The index still says "collecting" when a host reboot or a removal killed the collector without a final record.
            var dead = d.GetProperty("state").GetString() == "collecting" && !await CollectorRunningAsync("pitr-mysql-collector-" + collectionId.ToString("N"), token);
            return Response(200, dead ? "failed" : d.GetProperty("state").GetString()!, new
            {
                collectionId, snapshotId, sealedFiles = d.GetProperty("sealedFiles").GetInt32(),
                snapshotCompletedAtUtc = d.GetProperty("snapshotCompletedAtUtc").GetString(),
                coverageEndUtc = d.GetProperty("coverageEndUtc").ValueKind == JsonValueKind.String ? d.GetProperty("coverageEndUtc").GetString() : null,
                code = dead ? "collector_not_running" : d.GetProperty("code").ValueKind == JsonValueKind.String && Regex.IsMatch(d.GetProperty("code").GetString()!, "^[a-z0-9_]{1,80}$")
                    ? d.GetProperty("code").GetString() : null
            });
        }
        catch (OperationFailure ex) { return Response(ex.Status, "rejected", new { code = ex.Code }); }
        catch (OperationCanceledException) { return Response(504, "failed", new { code = "operation_timeout" }); }
        catch (Exception) { return Response(502, "failed", new { code = "operation_failed" }); }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            foreach (var id in runtimes) await Remove(id, companyId, operationId, engine, cleanup.Token);
        }
    }

    private async Task<IResult> ExecuteManagedAsync(string engine, string operation, Guid companyId, Guid operationId,
        Guid snapshotId, JsonElement parameters, CancellationToken ct)
    {
        IResult Response(int status, string state, object details) => Results.Json(new { operationId, engine, operation, state, details }, statusCode: status);
        if (!gate.Wait(0)) return Response(409, "rejected", new { code = "operations_busy" });
        var runtimes = new List<string>();
        string? retainedCollector = null;
        var cleaned = true;
        IResult result;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMinutes(15));
        var token = deadline.Token;
        try
        {
            var storage = config["DUNCKOPS_LOCAL_BACKUP_VOLUME"] ?? "dunckops-local-backups";
            var imageName = config[engine == "mysql" ? "MYSQL_OPERATIONS_RUNTIME_IMAGE" : "MARIADB_OPERATIONS_RUNTIME_IMAGE"]
                ?? $"dunckops-{engine}-operations-runtime:development";
            ContainerInspectResponse? collector = null;
            var collectionId = Guid.Empty;
            if (operation == "stop-log-collection")
            {
                collectionId = Guid.Parse(parameters.GetProperty("collectionId").GetString()!);
                // No container: nothing collects under this id (host reboot or earlier removal), so the stop is definitive.
                try { collector = await docker.Containers.InspectContainerAsync("pitr-mysql-collector-" + collectionId.ToString("N"), token); }
                catch (DockerContainerNotFoundException)
                {
                    // Seal the abandoned chain as failed so its logs can be deleted, then report the definitive stop.
                    if (!Regex.IsMatch(storage, "^[a-zA-Z0-9][a-zA-Z0-9_.-]{1,254}$")) throw new OperationFailure("storage_invalid", 503);
                    var sealer = await RuntimeImageCache.EnsureAsync(docker, config, imageName, token);
                    if (!ImageId(sealer.ID)) throw new OperationFailure("image_invalid", 503);
                    await RunManagedRuntimeAsync(sealer.ID, storage, Labels("runtime"), "none",
                        new { companyId, operationId, collectionId, mode = "abandon" }, true, false, runtimes, token);
                    throw new OperationFailure("collector_failed_stopped", 422);
                }
                if (Label(collector.Config.Labels, "pitr.mysql-operations") != "collector" ||
                    Label(collector.Config.Labels, "pitr.company-id") != companyId.ToString("D") ||
                    Label(collector.Config.Labels, "pitr.operation-id") != collectionId.ToString("D") || Label(collector.Config.Labels, "pitr.engine") != engine ||
                    !Guid.TryParseExact(Label(collector.Config.Labels, "pitr.snapshot-id"), "D", out snapshotId))
                    throw new OperationFailure("collector_unauthorized", 403);
                var snapshots = collector.Mounts.SingleOrDefault(m => m.Destination == "/backups");
                var archive = collector.Mounts.SingleOrDefault(m => m.Destination == "/archive");
                if (snapshots?.Type != "volume" || snapshots.RW || archive?.Type != "volume" || !archive.RW || archive.Name != snapshots.Name)
                    throw new OperationFailure("collector_storage_invalid", 403);
                storage = snapshots.Name;
                imageName = collector.Image;
                // Stop does not depend on today's image/volume override; use the owned collector's original resources.
                if (collector.State.Running)
                {
                    using var stopDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    stopDeadline.CancelAfter(TimeSpan.FromSeconds(60));
                    await docker.Containers.StopContainerAsync(collector.ID, new ContainerStopParameters { WaitBeforeKillSeconds = 45 }, stopDeadline.Token);
                }
                var stopped = await docker.Containers.InspectContainerAsync(collector.ID, token);
                if (stopped.State.Running) throw new OperationFailure("collector_not_cleanly_stopped", 422);
                if (stopped.State.ExitCode != 0)
                {
                    await docker.Containers.RemoveContainerAsync(collector.ID, new ContainerRemoveParameters { RemoveVolumes = false }, token);
                    throw new OperationFailure("collector_failed_stopped", 422);
                }
            }
            if (!Regex.IsMatch(storage, "^[a-zA-Z0-9][a-zA-Z0-9_.-]{1,254}$")) throw new OperationFailure("storage_invalid", 503);
            var backup = await docker.Volumes.InspectAsync(storage, token);
            if (backup.Driver != "local" || backup.Options?.Count > 0) throw new OperationFailure("storage_invalid", 503);
            var image = await RuntimeImageCache.EnsureAsync(docker, config, imageName, token);
            if (!ImageId(image.ID) || image.Config?.Volumes?.Keys.Any(p => p is not ("/var/lib/mysql" or "/backup" or "/backups")) == true)
                throw new OperationFailure("image_invalid", 503);
            if (operation == "stop-log-collection")
            {
                var reply = await RunManagedRuntimeAsync(image.ID, storage, Labels("runtime"), "none", new
                { companyId, operationId, snapshotId, collectionId, mode = "collection-status" }, false, false, runtimes, token);
                await docker.Containers.RemoveContainerAsync(collector!.ID, new ContainerRemoveParameters { RemoveVolumes = false }, token);
                result = Response(200, "stopped", reply.Details);
            }
            else
            {
                ContainerInspectResponse? target = null;
                if (operation == "promote-standby")
                {
                    target = await docker.Containers.InspectContainerAsync(parameters.GetProperty("targetContainer").GetString(), token);
                    if (Label(target.Config.Labels, "pitr.mysql-standby") != "true" || Label(target.Config.Labels, "pitr.mysql-operations") != "target" ||
                        Label(target.Config.Labels, "pitr.company-id") != companyId.ToString("D") || Label(target.Config.Labels, "pitr.engine") != engine ||
                        !Guid.TryParseExact(Label(target.Config.Labels, "pitr.snapshot-id"), "D", out snapshotId) ||
                        !Guid.TryParseExact(Label(target.Config.Labels, "pitr.operation-id"), "D", out _) || target.State.Running != true ||
                        target.HostConfig.PortBindings?.Count > 0 || target.NetworkSettings.Networks.Count != 1)
                        throw new OperationFailure("standby_unauthorized", 403);
                    if (!Regex.IsMatch(target.Name ?? "", "^/pitr-mysql-restore-[a-f0-9]{32}$") || target.Mounts.Count != 1 ||
                        target.Mounts[0].Type != "volume" || target.Mounts[0].Destination != "/var/lib/mysql" || !target.Mounts[0].RW ||
                        !Regex.IsMatch(target.Mounts[0].Name ?? "", "^pitr-mysql-target-[a-f0-9]{32}$"))
                        throw new OperationFailure("standby_volume_invalid", 403);
                    var ownedVolume = await docker.Volumes.InspectAsync(target.Mounts[0].Name, token);
                    if (ownedVolume.Driver != "local" || ownedVolume.Options?.Count > 0 ||
                        Label(ownedVolume.Labels, "pitr.mysql-operations") != "target" || Label(ownedVolume.Labels, "pitr.company-id") != companyId.ToString("D") ||
                        Label(ownedVolume.Labels, "pitr.engine") != engine || Label(ownedVolume.Labels, "pitr.snapshot-id") != snapshotId.ToString("D") ||
                        Label(ownedVolume.Labels, "pitr.operation-id") != Label(target.Config.Labels, "pitr.operation-id"))
                        throw new OperationFailure("standby_volume_invalid", 403);
                }
                var inspect = await RunManagedRuntimeAsync(image.ID, storage, Labels("runtime"), "none", new
                { companyId, operationId, snapshotId, mode = "inspect" }, false, false, runtimes, token);
                var manifestHash = inspect.Details.GetProperty("manifestSha256").GetString()!;
                var source = await docker.Containers.InspectContainerAsync(inspect.Details.GetProperty("sourceContainerId").GetString(), token);
                if (Label(source.Config.Labels, "pitr.managed") != "true" || Label(source.Config.Labels, "pitr.company-id") != companyId.ToString("D") ||
                    source.State.Running != true || source.State.Paused || source.State.Restarting || source.HostConfig.NetworkMode.StartsWith("container:") || source.HostConfig.NetworkMode == "host")
                    throw new OperationFailure("source_unauthorized", 403);
                if (operation == "start-log-collection")
                {
                    var requested = await docker.Containers.InspectContainerAsync(parameters.GetProperty("sourceContainer").GetString(), token);
                    if (requested.ID != source.ID) throw new OperationFailure("source_snapshot_mismatch", 403);
                    var reply = await RunManagedRuntimeAsync(image.ID, storage, Labels("collector"), "container:" + source.ID, new
                    {
                        companyId, operationId, snapshotId, mode = "collect", collectionId = operationId,
                        sourceContainerId = source.ID, manifestSha256 = manifestHash, runtimeImageId = image.ID,
                        username = parameters.GetProperty("username").GetString(), password = parameters.GetProperty("password").GetString()
                    }, true, true, runtimes, token);
                    if (!Fields(reply.Details, "collectionId", "snapshotId", "manifestSha256", "sourceContainerId", "state", "continuous") ||
                        reply.Details.GetProperty("collectionId").GetString() != operationId.ToString("D") ||
                        reply.Details.GetProperty("snapshotId").GetString() != snapshotId.ToString("D") || reply.Details.GetProperty("state").GetString() != "collecting" ||
                        reply.Details.GetProperty("sourceContainerId").GetString() != source.ID ||
                        reply.Details.GetProperty("manifestSha256").GetString() != manifestHash || reply.Details.GetProperty("continuous").ValueKind != JsonValueKind.True)
                        throw new OperationFailure("collector_response_invalid", 502);
                    runtimes.Remove("pitr-mysql-collector-" + operationId.ToString("N"));
                    retainedCollector = reply.ContainerId;
                    result = Response(200, "collecting", new { collectionId = operationId, collectorContainerId = reply.ContainerId, snapshotId, manifestSha256 = manifestHash, continuous = true });
                }
                else
                {
                    var networkId = Label(target!.Config.Labels, "pitr.standby-network-id");
                    if (networkId is null || target.ID == source.ID || source.Mounts.Any(m => m.Type == "volume" && m.Name == target.Mounts[0].Name) ||
                        Label(target.Config.Labels, "pitr.source-container-id") != source.ID || target.HostConfig.NetworkMode != networkId)
                        throw new OperationFailure("standby_network_invalid", 403);
                    var network = await docker.Networks.InspectNetworkAsync(networkId, token);
                    if (!network.Internal || network.Driver != "bridge" || Label(network.Labels, "pitr.mysql-operations") != "standby-network" ||
                        Label(network.Labels, "pitr.engine") != engine || Label(network.Labels, "pitr.company-id") != companyId.ToString("D") ||
                        Label(network.Labels, "pitr.operation-id") != Label(target.Config.Labels, "pitr.operation-id") ||
                        network.Containers.Count != 2 || !network.Containers.ContainsKey(source.ID) || !network.Containers.ContainsKey(target.ID))
                        throw new OperationFailure("standby_network_invalid", 403);
                    var reply = await RunManagedRuntimeAsync(image.ID, storage, Labels("runtime"), "container:" + target.ID, new
                    {
                        companyId, operationId, snapshotId, mode = "promote", sourceContainerId = source.ID, targetContainerId = target.ID,
                        manifestSha256 = manifestHash, catchUp = parameters.GetProperty("catchUp").GetBoolean(), allowDataLoss = parameters.GetProperty("allowDataLoss").GetBoolean(),
                        username = parameters.GetProperty("username").GetString(), password = parameters.GetProperty("password").GetString()
                    }, true, false, runtimes, token);
                    result = Response(200, "promoted", reply.Details);
                }
            }
        }
        catch (OperationFailure ex)
        {
            Console.Error.WriteLine($"[mysql-operations] engine={engine} operation={operation} operationId={operationId} code={ex.Code}");
            result = Response(ex.Status, "rejected", new { code = ex.Code });
        }
        catch (OperationCanceledException) { result = Response(504, "failed", new { code = "operation_timeout" }); }
        catch (DockerImageNotFoundException) { result = Response(503, "disabled", new { code = "image_unavailable" }); }
        catch (DockerContainerNotFoundException) { result = Response(403, "rejected", new { code = "owned_container_unavailable" }); }
        catch (Exception) { result = Response(502, "failed", new { code = "operation_failed" }); }
        using (var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(90)))
        {
            foreach (var name in runtimes.AsEnumerable().Reverse()) cleaned &= await Remove(name, companyId, operationId, engine, cleanup.Token);
            if (!cleaned && retainedCollector is not null) await Remove(retainedCollector, companyId, operationId, engine, cleanup.Token);
        }
        if (cleaned) gate.Release();
        else return Response(502, "cleanup-required", new { code = "owned_resource_cleanup_incomplete", collectorContainerId = retainedCollector });
        return result;

        Dictionary<string, string> Labels(string kind) => new()
        {
            ["pitr.mysql-operations"] = kind, ["pitr.company-id"] = companyId.ToString("D"), ["pitr.operation-id"] = operationId.ToString("D"),
            ["pitr.engine"] = engine, ["pitr.snapshot-id"] = snapshotId.ToString("D")
        };
    }
}
