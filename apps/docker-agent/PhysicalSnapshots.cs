using Docker.DotNet;
using Docker.DotNet.Models;
using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

// Independent from the permissive container discovery and PostgreSQL backup paths.
internal sealed class PhysicalSnapshots(IDockerClient docker, IConfiguration configuration)
{
    private const int OutputLimit = 8 * 1024 * 1024;
    private readonly SemaphoreSlim gate = new(1, 1);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 32
    };

    public async Task<IResult> CheckAbsenceAsync(Guid companyId, Guid snapshotId, CancellationToken ct)
    {
        if (companyId == Guid.Empty || snapshotId == Guid.Empty) return Results.BadRequest();
        if (!gate.Wait(0)) return Results.Conflict();
        try
        {
            var self = await docker.Containers.InspectContainerAsync(Environment.MachineName, ct);
            var volume = configuration["DUNCKOPS_LOCAL_BACKUP_VOLUME"] ?? "dunckops-local-backups";
            if (self.Mounts?.Any(m => m.Type == "volume" && m.Name == volume && m.Destination == "/backups") != true)
                return Results.Conflict();

            var runtimes = await docker.Containers.ListContainersAsync(new ContainersListParameters
            {
                All = true,
                Filters = new Dictionary<string, IDictionary<string, bool>>
                {
                    ["label"] = new Dictionary<string, bool> { [$"pitr.snapshot-id={snapshotId:D}"] = true }
                }
            }, ct);
            if (runtimes.Count != 0) return Results.Conflict();

            var parent = "/backups";
            if (File.GetAttributes(parent) != FileAttributes.Directory) return Results.Conflict();
            foreach (var part in new[] { "physical-snapshots", companyId.ToString("N") })
            {
                parent = Path.Combine(parent, part);
                var attributes = SnapshotPathAttributes(parent);
                if (attributes is null) return Results.NoContent();
                if (attributes != FileAttributes.Directory) return Results.Conflict();
            }
            var path = Path.Combine(parent, snapshotId.ToString("N"));
            return SnapshotPathAttributes(path) is null && SnapshotPathAttributes(path + ".staging") is null
                ? Results.NoContent() : Results.Conflict();
        }
        catch (Exception ex) when (ex is DockerApiException or IOException or UnauthorizedAccessException)
        {
            return Results.Conflict();
        }
        finally { gate.Release(); }
    }

    private static FileAttributes? SnapshotPathAttributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public async Task<IResult> ExecuteAsync(HttpRequest http, CancellationToken cancellationToken)
    {
        if (!bool.TryParse(configuration["PHYSICAL_SNAPSHOTS_ENABLED"], out var enabled) || !enabled)
            return Error(503, "Physical snapshots are disabled.", "physical_snapshot.disabled");

        PhysicalSnapshotRequest request;
        try
        {
            if (!http.HasJsonContentType() || http.ContentLength > 64 * 1024)
                return Error(400, "Invalid physical snapshot request.");
            using var readDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            readDeadline.CancelAfter(TimeSpan.FromSeconds(30));
            using var body = new MemoryStream();
            var buffer = new byte[4096];
            try
            {
                int count;
                while ((count = await http.Body.ReadAsync(buffer, readDeadline.Token)) > 0)
                {
                    if (body.Length + count > 64 * 1024)
                        return Error(400, "Invalid physical snapshot request.");
                    body.Write(buffer, 0, count);
                }
                using var document = JsonDocument.Parse(body.GetBuffer().AsMemory(0, (int)body.Length));
                if (!ExactFields(document.RootElement, "companyId", "snapshotId", "engine", "sourceContainer", "username", "password", "allowBriefLocks"))
                    return Error(400, "Invalid physical snapshot request.");
                request = document.RootElement.Deserialize<PhysicalSnapshotRequest>(JsonOptions)!;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(buffer);
                CryptographicOperations.ZeroMemory(body.GetBuffer());
            }
            if (request is null || request.CompanyId == Guid.Empty || request.SnapshotId == Guid.Empty ||
                request.Engine is not ("mysql" or "mariadb") || !request.AllowBriefLocks ||
                !SafeContainerReference(request.SourceContainer) ||
                string.IsNullOrWhiteSpace(request.Username) || request.Username.Length > 256 ||
                string.IsNullOrEmpty(request.Password) || request.Password.Length > 4096 ||
                request.Username.Any(char.IsControl) || request.Password.Any(char.IsControl))
                return Error(400, "Invalid physical snapshot request; brief locks must be explicitly allowed.");
        }
        catch (Exception ex) when (ex is JsonException or IOException or OperationCanceledException)
        {
            return Error(400, "Invalid physical snapshot request.");
        }

        if (!gate.Wait(0))
            return Error(409, "Another physical snapshot is already running.");

        string? runtimeId = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var minutes = int.TryParse(configuration["PHYSICAL_SNAPSHOT_TIMEOUT_MINUTES"], out var configured) ? configured : 60;
        timeout.CancelAfter(TimeSpan.FromMinutes(Math.Clamp(minutes, 1, 120)));
        var token = timeout.Token;
        try
        {
            ContainerInspectResponse source;
            try
            {
                source = await docker.Containers.InspectContainerAsync(request.SourceContainer, token);
            }
            catch (DockerContainerNotFoundException)
            {
                return Error(403, "Physical snapshot source is not authorized.");
            }
            var labels = source.Config?.Labels;
            var bootstrapTmpfs = source.HostConfig?.Tmpfs is { Count: 1 } tmpfs &&
                tmpfs.TryGetValue("/run/engine-provisioning", out var tmpfsOptions) &&
                tmpfsOptions == "rw,noexec,nosuid,size=1m,mode=0700";
            if (labels is null || !labels.TryGetValue("pitr.managed", out var managed) || managed != "true" ||
                !labels.TryGetValue("pitr.company-id", out var company) || company != request.CompanyId.ToString("D"))
                return Error(403, "Physical snapshot source is not authorized.");

            // Only the standard named datadir is supported. Never inherit mounts or source environment.
            if (source.State?.Running != true || source.State.Paused || source.State.Restarting ||
                labels.Keys.Any(k => k.StartsWith("com.docker.swarm.", StringComparison.Ordinal) ||
                    k.StartsWith("io.kubernetes.", StringComparison.Ordinal)) ||
                source.HostConfig?.NetworkMode?.StartsWith("container:", StringComparison.Ordinal) == true ||
                source.HostConfig?.Tmpfs?.Count > 0 && !bootstrapTmpfs ||
                source.Mounts is null || source.Mounts.Count != 1 ||
                source.Mounts[0].Type != "volume" || source.Mounts[0].Destination != "/var/lib/mysql" ||
                !SafeVolumeName(source.Mounts[0].Name) || !source.Mounts[0].RW ||
                (source.Config?.Cmd?.Any(arg => arg.Contains("--datadir", StringComparison.OrdinalIgnoreCase) ||
                    arg.Contains("--defaults", StringComparison.OrdinalIgnoreCase)) ?? false))
                return Error(422, "Source requires a running standalone server with only a standard named datadir volume.");

            // Image VOLUME declarations also produce named-looking inspect entries.
            // Require exactly one explicit declaration matching the actual datadir volume.
            var declaredMounts = source.HostConfig?.Mounts?.Where(m => m.Target == "/var/lib/mysql").ToArray() ?? [];
            var declaredBinds = source.HostConfig?.Binds?.Select(b => b.Split(':'))
                .Where(parts => parts.Length >= 2 && parts[1] == "/var/lib/mysql").ToArray() ?? [];
            if (declaredMounts.Length + declaredBinds.Length != 1 ||
                (declaredMounts.Length == 1 && (declaredMounts[0].Type != "volume" ||
                    declaredMounts[0].Source != source.Mounts[0].Name || declaredMounts[0].ReadOnly)) ||
                (declaredBinds.Length == 1 && (declaredBinds[0].Length is not (2 or 3) ||
                    declaredBinds[0][0] != source.Mounts[0].Name)))
                return Error(422, "Source datadir must be an explicitly declared named volume.");

            var backupVolume = configuration["DUNCKOPS_LOCAL_BACKUP_VOLUME"] ?? "dunckops-local-backups";
            if (!SafeVolumeName(backupVolume) || backupVolume == source.Mounts[0].Name)
                return Error(503, "Physical snapshot storage configuration is invalid.");
            var datadir = await docker.Volumes.InspectAsync(source.Mounts[0].Name, token);
            if (datadir.Driver != "local" || datadir.Options?.Count > 0 ||
                datadir.Mountpoint != source.Mounts[0].Source)
                return Error(422, "Source requires a standard local named volume without driver options or subpaths.");
            try
            {
                var storage = await docker.Volumes.InspectAsync(backupVolume, token);
                if (storage.Driver != "local" || storage.Options?.Count > 0)
                    return Error(503, "Physical snapshot storage requires a standard local named volume.");
            }
            catch (DockerApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                // Docker creates a missing named backup volume using its local driver.
            }

            var imageName = request.Engine == "mysql"
                ? configuration["MYSQL_SNAPSHOT_RUNTIME_IMAGE"] ?? "dunckops-mysql-snapshot-runtime:development"
                : configuration["MARIADB_SNAPSHOT_RUNTIME_IMAGE"] ?? "dunckops-mariadb-snapshot-runtime:development";
            ImageInspectResponse image;
            try
            {
                image = await RuntimeImageCache.EnsureAsync(docker, configuration, imageName, token);
            }
            catch (DockerImageNotFoundException)
            {
                return Error(503, "Physical snapshot runtime image is not installed.", "physical_snapshot.image_unavailable");
            }
            if (image.ID is null || !Regex.IsMatch(image.ID, "^sha256:[a-f0-9]{64}$", RegexOptions.CultureInvariant))
                return Error(503, "Physical snapshot runtime image is invalid.");
            if (image.Config?.Volumes?.Keys.Any(path => path is not ("/var/lib/mysql" or "/backups" or "/backup")) == true)
                return Error(503, "Physical snapshot runtime image declares unsupported volumes.");

            // Keep a unique owned name for cleanup if Docker creates the container but
            // cancellation interrupts the create response before its ID is delivered.
            runtimeId = "pitr-physical-snapshot-" + Guid.NewGuid().ToString("N");
            var created = await docker.Containers.CreateContainerAsync(new CreateContainerParameters
            {
                Name = runtimeId,
                Image = image.ID,
                User = "0:0",
                StopSignal = "SIGTERM",
                OpenStdin = true,
                StdinOnce = true,
                AttachStdin = true,
                AttachStdout = true,
                AttachStderr = true,
                Tty = false,
                Labels = new Dictionary<string, string>
                {
                    ["pitr.physical-snapshot-runtime"] = "true",
                    ["pitr.company-id"] = request.CompanyId.ToString("D"),
                    ["pitr.snapshot-id"] = request.SnapshotId.ToString("D")
                },
                HostConfig = new HostConfig
                {
                    NetworkMode = "container:" + source.ID,
                    ReadonlyRootfs = true,
                    CapDrop = ["ALL"],
                    CapAdd = ["DAC_READ_SEARCH", "DAC_OVERRIDE", "CHOWN", "FOWNER"],
                    SecurityOpt = ["no-new-privileges:true"],
                    PidsLimit = 256,
                    LogConfig = new LogConfig { Type = "none" },
                    Tmpfs = new Dictionary<string, string>
                    {
                        ["/run/physical-snapshot"] = "rw,noexec,nosuid,size=16m,mode=0700",
                        ["/tmp"] = "rw,noexec,nosuid,size=64m,mode=1777",
                        // Mask Percona's inherited VOLUME: no anonymous persistent volume to leak.
                        ["/backup"] = "rw,noexec,nosuid,size=16m,mode=0700"
                    },
                    Mounts =
                    [
                        new Mount { Type = "volume", Source = source.Mounts[0].Name, Target = "/var/lib/mysql", ReadOnly = true,
                            VolumeOptions = new VolumeOptions { NoCopy = true } },
                        new Mount { Type = "volume", Source = backupVolume, Target = "/backups", ReadOnly = false,
                            VolumeOptions = new VolumeOptions { NoCopy = true } }
                    ]
                }
            }, token);
            runtimeId = created.ID;
            // Explicit upgrade is required for bidirectional attach through Docker proxies.
            using var attachConfiguration = new DockerClientConfiguration(docker.Configuration.EndpointBaseUri,
                credentials: new AttachTransport(),
                defaultHttpRequestHeaders: new Dictionary<string, string> { ["Connection"] = "Upgrade", ["Upgrade"] = "tcp" });
            using var attachClient = attachConfiguration.CreateClient();
            using var stream = await attachClient.Containers.AttachContainerAsync(runtimeId, false,
                new ContainerAttachParameters { Stream = true, Stdin = false, Stdout = true, Stderr = true, Logs = "0" }, token);
            // Separate input attach allows full disconnect to deliver EOF even through Docker proxies,
            // without losing the output stream or persisting container logs.
            using (var input = await attachClient.Containers.AttachContainerAsync(runtimeId, false,
                new ContainerAttachParameters { Stream = true, Stdin = true, Stdout = false, Stderr = false, Logs = "0" }, token))
            {
                if (!await docker.Containers.StartContainerAsync(runtimeId, new ContainerStartParameters(), token))
                    return Error(502, "Physical snapshot runtime could not start.");
                var payload = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    request.CompanyId, request.SnapshotId, request.Engine, sourceContainerId = source.ID,
                    runtimeImageId = image.ID, request.Username, request.Password, allowBriefLocks = true
                }, JsonOptions);
                try
                {
                    await input.WriteAsync(payload, 0, payload.Length, token);
                    await input.WriteAsync(new byte[] { (byte)'\n' }, 0, 1, token);
                    input.CloseWrite();
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(payload);
                }
            }

            // Drain before waiting: Docker attach backpressure must not deadlock the backup.
            using var output = new MemoryStream();
            using var diagnostics = new MemoryStream();
            var chunk = new byte[8192];
            long total = 0;
            while (true)
            {
                var read = await stream.ReadOutputAsync(chunk, 0, chunk.Length, token);
                if (read.EOF) break;
                total += read.Count;
                if (total > OutputLimit)
                    return Error(502, "Physical snapshot runtime response exceeded the limit.");
                if (read.Target == MultiplexedStream.TargetStream.StandardOut)
                    output.Write(chunk, 0, read.Count);
                else if (diagnostics.Length + read.Count <= 4096)
                    diagnostics.Write(chunk, 0, read.Count);
            }
            var exit = await docker.Containers.WaitContainerAsync(runtimeId, token);
            if (exit.StatusCode != 0)
            {
                // Only emit fixed diagnostic codes, never the runtime’s stderr or native command output.
                var stderr = System.Text.Encoding.UTF8.GetString(diagnostics.GetBuffer(), 0, (int)diagnostics.Length);
                var reason = stderr.Contains("\"code\": \"sql_diagnostic_failed\"", StringComparison.Ordinal) ? "sql_diagnostic_failed" :
                    stderr.Contains("\"code\": \"cleanup_failed\"", StringComparison.Ordinal) ? "cleanup_failed" : "runtime_failed";
                Console.Error.WriteLine($"Physical snapshot {request.SnapshotId:D} exited with {exit.StatusCode} ({reason})");
                return Error(422, "Physical snapshot runtime rejected or failed the backup.", "physical_snapshot.runtime_failed");
            }

            try
            {
                using var result = JsonDocument.Parse(output.GetBuffer().AsMemory(0, (int)output.Length), new JsonDocumentOptions { MaxDepth = 32 });
                if (!ValidResult(result.RootElement, request, source.ID, image.ID))
                    return Error(502, "Physical snapshot runtime returned an invalid manifest.");
                if (!await VerifyManifestAsync(runtimeId, result.RootElement, token))
                    return Error(502, "Physical snapshot manifest verification failed.");
                return Results.Json(result.RootElement.Clone());
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or OverflowException)
            {
                return Error(502, "Physical snapshot runtime returned an invalid manifest.");
            }
        }
        catch (OperationCanceledException)
        {
            return Error(504, "Physical snapshot execution was cancelled or timed out.");
        }
        catch (DockerImageNotFoundException)
        {
            return Error(503, "Physical snapshot runtime image is not installed.", "physical_snapshot.image_unavailable");
        }
        catch (Exception)
        {
            return Error(502, "Physical snapshot execution failed.");
        }
        finally
        {
            // Independent, finite cleanup; never remove the source or any volume.
            // Host crashes or exhausted grace can leave staging for operator cleanup.
            var removed = runtimeId is null;
            try
            {
                if (runtimeId is not null)
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    var force = false;
                    try
                    {
                        using var stopDeadline = CancellationTokenSource.CreateLinkedTokenSource(cleanup.Token);
                        stopDeadline.CancelAfter(TimeSpan.FromSeconds(20));
                        var runtime = await docker.Containers.InspectContainerAsync(runtimeId, stopDeadline.Token);
                        if (runtime.State?.Running == true)
                        {
                            // The entrypoint handles SIGTERM, stops its native process group,
                            // and deletes staging in finally before Docker resorts to SIGKILL.
                            await docker.Containers.StopContainerAsync(runtimeId,
                                new ContainerStopParameters { WaitBeforeKillSeconds = 15 }, stopDeadline.Token);
                        }
                    }
                    catch (DockerContainerNotFoundException) { throw; }
                    catch (Exception) { force = true; }
                    try
                    {
                        await docker.Containers.RemoveContainerAsync(runtimeId,
                            new ContainerRemoveParameters { Force = force, RemoveVolumes = false }, cleanup.Token);
                    }
                    catch (DockerApiException ex) when (!force && ex.StatusCode == System.Net.HttpStatusCode.Conflict)
                    {
                        // An already accepted start can race inspection of a created container.
                        // Give that owned runtime the same SIGTERM grace before force removal.
                        using var stopDeadline = CancellationTokenSource.CreateLinkedTokenSource(cleanup.Token);
                        stopDeadline.CancelAfter(TimeSpan.FromSeconds(20));
                        try
                        {
                            await docker.Containers.StopContainerAsync(runtimeId,
                                new ContainerStopParameters { WaitBeforeKillSeconds = 15 }, stopDeadline.Token);
                        }
                        catch (Exception) { /* Force fallback remains bounded by the cleanup deadline. */ }
                        await docker.Containers.RemoveContainerAsync(runtimeId,
                            new ContainerRemoveParameters { Force = true, RemoveVolumes = false }, cleanup.Token);
                    }
                    removed = true;
                }
            }
            catch (DockerContainerNotFoundException) { removed = true; }
            catch (Exception) { /* Docker may be unavailable; no unsafe retries or native logs. */ }
            finally
            {
                // Fail closed if cleanup cannot be confirmed: no concurrent orphaned runtime.
                if (removed) gate.Release();
            }
        }
    }

    private async Task<bool> VerifyManifestAsync(string runtimeId, JsonElement result, CancellationToken token)
    {
        var archive = await docker.Containers.GetArchiveFromContainerAsync(runtimeId,
            new GetArchiveFromContainerParameters { Path = "/backups/" + Text(result, "relativePath") + "/manifest.json" }, false, token);
        using var stream = archive.Stream;
        using var tar = new MemoryStream();
        var chunk = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(chunk, token)) > 0)
        {
            if (tar.Length + count > OutputLimit + 64 * 1024) return false;
            tar.Write(chunk, 0, count);
        }
        tar.Position = 0;
        using var reader = new TarReader(tar);
        var entry = await reader.GetNextEntryAsync(false, token);
        if (entry is null || entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) ||
            entry.Name != "manifest.json" || entry.Length > OutputLimit || entry.DataStream is null) return false;
        using var content = new MemoryStream();
        await entry.DataStream.CopyToAsync(content, token);
        if (await reader.GetNextEntryAsync(false, token) is not null) return false;
        var bytes = content.GetBuffer().AsSpan(0, (int)content.Length);
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != Text(result, "manifestSha256")) return false;
        using var persisted = JsonDocument.Parse(content.GetBuffer().AsMemory(0, (int)content.Length));
        return JsonElement.DeepEquals(persisted.RootElement, result.GetProperty("manifest"));
    }

    private static bool ValidResult(JsonElement result, PhysicalSnapshotRequest request, string sourceId, string imageId)
    {
        var prefix = $"physical-snapshots/{request.CompanyId:N}/{request.SnapshotId:N}";
        if (!ExactFields(result, "snapshotId", "engine", "state", "scope", "relativePath", "manifestSha256", "manifest") ||
            !Identity(result, request.SnapshotId, request.Engine) || Text(result, "relativePath") != prefix ||
            !Hash(Text(result, "manifestSha256"))) return false;
        var manifest = result.GetProperty("manifest");
        if (!ExactFields(manifest, "schemaVersion", "snapshotId", "companyId", "engine", "scope", "state",
            "sourceContainerId", "serverVersion", "toolVersion", "runtimeImageId", "startedAt", "completedAt",
            "checkpoint", "binlog", "artifacts", "restoreValidated", "encrypted") ||
            manifest.GetProperty("schemaVersion").GetInt32() != 1 || !Identity(manifest, request.SnapshotId, request.Engine) ||
            Text(manifest, "companyId") != request.CompanyId.ToString("D") ||
            Text(manifest, "sourceContainerId") != sourceId || Text(manifest, "runtimeImageId") != imageId ||
            !SafeMetadata(Text(manifest, "serverVersion")) || !SafeMetadata(Text(manifest, "toolVersion")) ||
            manifest.GetProperty("restoreValidated").ValueKind != JsonValueKind.False ||
            manifest.GetProperty("encrypted").ValueKind != JsonValueKind.False ||
            !manifest.GetProperty("startedAt").TryGetDateTimeOffset(out var started) ||
            !manifest.GetProperty("completedAt").TryGetDateTimeOffset(out var completed) ||
            started.Offset != TimeSpan.Zero || completed.Offset != TimeSpan.Zero || completed < started ||
            completed > DateTimeOffset.UtcNow.AddMinutes(5)) return false;
        var checkpoint = manifest.GetProperty("checkpoint");
        if (!ExactFields(checkpoint, "fromLsn", "toLsn", "lastLsn") ||
            !Lsn(checkpoint.GetProperty("fromLsn"), out var fromLsn) || !Lsn(checkpoint.GetProperty("toLsn"), out var toLsn) ||
            !Lsn(checkpoint.GetProperty("lastLsn"), out var lastLsn) || fromLsn != 0 || toLsn == 0 || lastLsn < toLsn) return false;
        var binlog = manifest.GetProperty("binlog");
        if (!ExactFields(binlog, "file", "position", "gtid", "gtidFormat") ||
            !NullableText(binlog.GetProperty("file"), 256) ||
            !NullableText(binlog.GetProperty("gtid"), 128 * 1024) ||
            !NullableText(binlog.GetProperty("gtidFormat"), 64) ||
            (binlog.GetProperty("position").ValueKind != JsonValueKind.Null &&
                (!binlog.GetProperty("position").TryGetInt64(out var position) || position < 0))) return false;
        var artifacts = manifest.GetProperty("artifacts");
        if (artifacts.ValueKind != JsonValueKind.Array || artifacts.GetArrayLength() is < 1 or > 10000) return false;
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var artifact in artifacts.EnumerateArray())
        {
            if (!ExactFields(artifact, "path", "sizeBytes", "sha256") ||
                !SafeRelativePath(Text(artifact, "path")) || !paths.Add(Text(artifact, "path")!) ||
                !artifact.GetProperty("sizeBytes").TryGetInt64(out var size) || size < 0 ||
                !Hash(Text(artifact, "sha256"))) return false;
        }
        return true;
    }

    private static bool Identity(JsonElement value, Guid snapshotId, string engine) =>
        Text(value, "snapshotId") == snapshotId.ToString("D") && Text(value, "engine") == engine &&
        Text(value, "state") == "prepared" && Text(value, "scope") == "instance";
    private static string? Text(JsonElement value, string field) => value.GetProperty(field).GetString();
    private static bool ExactFields(JsonElement value, params string[] names) => value.ValueKind == JsonValueKind.Object &&
        value.EnumerateObject().Count() == names.Length && names.All(n => value.TryGetProperty(n, out _));
    private static bool Hash(string? value) => value is not null && Regex.IsMatch(value, "^[a-f0-9]{64}$", RegexOptions.CultureInvariant);
    private static bool SafeContainerReference(string? value) => value is not null && value.Length <= 128 &&
        Regex.IsMatch(value, "^[a-zA-Z0-9][a-zA-Z0-9_.-]*$", RegexOptions.CultureInvariant);
    private static bool SafeVolumeName(string? value) => value is not null && value.Length <= 255 &&
        Regex.IsMatch(value, "^[a-zA-Z0-9][a-zA-Z0-9_.-]+$", RegexOptions.CultureInvariant);
    private static bool SafeMetadata(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 256 && !value.Any(char.IsControl);
    private static bool SafeRelativePath(string? value) => value is not null && value.Length <= 1024 &&
        value.Split('/').All(p => p.Length > 0 && p is not ("." or "..") &&
            !p.Any(char.IsControl) && !p.Contains('\\') && !p.Contains(':'));
    private static bool Lsn(JsonElement value, out ulong lsn)
    {
        lsn = 0;
        return value.ValueKind == JsonValueKind.Number ? value.TryGetUInt64(out lsn) :
            value.ValueKind == JsonValueKind.String && Regex.IsMatch(value.GetString()!, "^[0-9]{1,20}$", RegexOptions.CultureInvariant) && ulong.TryParse(value.GetString(), out lsn);
    }
    private static bool NullableText(JsonElement value, int max) => value.ValueKind == JsonValueKind.Null ||
        (value.ValueKind == JsonValueKind.String && value.GetString()!.Length <= max && !value.GetString()!.Any(char.IsControl));

    private sealed class AttachTransport : Credentials
    {
        public override bool IsTlsCredentials() => false;
        public override HttpMessageHandler GetHandler(HttpMessageHandler innerHandler) => new UpgradeResponseHandler(innerHandler);
    }

    private sealed class UpgradeResponseHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var response = await base.SendAsync(request, token);
            // Docker.DotNet 3.125.15 incorrectly treats HTTP 101 as an error and drains
            // the hijacked stream. Normalize only this successful attach handshake.
            if (response.StatusCode == System.Net.HttpStatusCode.SwitchingProtocols)
                response.StatusCode = System.Net.HttpStatusCode.OK;
            return response;
        }
    }

    private static IResult Error(int status, string message, string? code = null) => Results.Json(new
    {
        code = code ?? (status switch
        {
            400 => "physical_snapshot.invalid_request",
            403 => "physical_snapshot.origin_unauthorized",
            409 => "physical_snapshot.busy",
            504 => "physical_snapshot.timeout",
            _ => "physical_snapshot.failed"
        }),
        message
    }, statusCode: status);
}

internal sealed record PhysicalSnapshotRequest(
    [property: JsonRequired] Guid CompanyId,
    [property: JsonRequired] Guid SnapshotId,
    [property: JsonRequired] string Engine,
    [property: JsonRequired] string SourceContainer,
    [property: JsonRequired] string Username,
    [property: JsonRequired] string Password,
    [property: JsonRequired] bool AllowBriefLocks)
{
    public override string ToString() => "PhysicalSnapshotRequest { credentials redacted }";
}
