using Docker.DotNet;
using Docker.DotNet.Models;
using Microsoft.AspNetCore.Mvc;
using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

internal static partial class EngineProvisioning
{
    private sealed record WalRequest(Guid ProtectionId, string SourceContainerId, int SourcePort, RemotePostgresRequest Source,
        Guid? BackupId = null, string? NativeName = null, string? BindingSha256 = null, Guid? ArchiveId = null);
    private sealed record WalHeader(string SystemIdentifier, int Timeline, long WalSegmentBytes);
    private static readonly SemaphoreSlim WalGate = new(1, 1);
    private const string WalBootstrap = "set -eu; umask 077; IFS= read -r encoded; " +
        "PGPASSWORD=$(printf '%s' \"$encoded\" | base64 -d); unset encoded; export PGPASSWORD PGCONNECT_TIMEOUT=5; " +
        "chown postgres:postgres /var/lib/postgresql/data; chmod 700 /var/lib/postgresql/data; " +
        "exec gosu postgres timeout --signal=TERM --kill-after=10s 6h /bin/sh -c \"$1\" receiver \"$2\"";
    private const string WalScript = "set -eu; umask 077; cd /var/lib/postgresql/data; test ! -e wal; " +
        "free=$(df -Pk . | awk 'NR==2 {print $4}'); test \"$free\" -gt 1048576; mkdir wal; " +
        "printf '%s' \"$1\" > receiver-proof.tmp; sync; mv receiver-proof.tmp receiver-proof; sync; " +
        "pg_receivewal --host=127.0.0.1 --port=5432 --username=postgres --no-password --directory=wal " +
        "--no-loop --synchronous --status-interval=5 & pid=$!; unset PGPASSWORD; " +
        "while kill -0 \"$pid\" 2>/dev/null; do free=$(df -Pk . | awk 'NR==2 {print $4}'); used=$(du -sk wal | cut -f 1); " +
        "if [ \"$free\" -lt 1048576 ] || [ \"$used\" -gt 262144 ]; then kill -TERM \"$pid\"; wait \"$pid\"; exit 1; fi; sleep 2; done; wait \"$pid\"";

    private static void MapRemotePostgresProtection(WebApplication app)
    {
        app.MapPost("/api/remote-postgres/protection/start", (WalRequest r, IDockerClient d, IConfiguration c, CancellationToken ct) =>
            WalAsync(r, d, c, false, false, ct)).WithMetadata(new RequestSizeLimitAttribute(8192));
        app.MapPost("/api/remote-postgres/protection/inspect", (WalRequest r, IDockerClient d, IConfiguration c, CancellationToken ct) =>
            WalAsync(r, d, c, true, false, ct)).WithMetadata(new RequestSizeLimitAttribute(8192));
        app.MapPost("/api/remote-postgres/protection/archive", (WalRequest r, IDockerClient d, IConfiguration c, CancellationToken ct) =>
            WalAsync(r, d, c, true, true, ct)).WithMetadata(new RequestSizeLimitAttribute(8192));
        app.MapPost("/api/remote-postgres/protection/stop", (WalRequest r, IDockerClient d, IConfiguration c, CancellationToken ct) =>
            WalAsync(r, d, c, true, false, ct, stop: true)).WithMetadata(new RequestSizeLimitAttribute(8192));
        app.MapPost("/api/remote-postgres/protection/fence-unstarted", (WalRequest r, IDockerClient d, IConfiguration c, CancellationToken ct) =>
            FenceUnstartedWalAsync(r, d, c, ct)).WithMetadata(new RequestSizeLimitAttribute(8192));
        app.MapPost("/api/remote-postgres/protection/wal-range", (WalRequest r, IDockerClient d, IConfiguration c, CancellationToken ct) =>
            ReadWalRangeAsync(r, d, c, ct)).WithMetadata(new RequestSizeLimitAttribute(8192));
    }

    private static async Task<IResult> WalAsync(WalRequest r, IDockerClient d, IConfiguration cfg, bool inspect, bool archive, CancellationToken ct, bool stop = false)
    {
        var s = r.Source;
        if (!bool.TryParse(cfg["REMOTE_POSTGRES_PROTECTION_ENABLED"], out var enabled) || !enabled)
            return Results.Json(new { code = "remote_postgres.protection_disabled" }, statusCode: 503);
        if (s is null || cfg["AGENT_KEY_FILE"] != AgentKeyFile.ExpectedPath ||
            !Guid.TryParse(cfg["AGENT_INSTANCE_ID"], out var identity) || identity == Guid.Empty || identity != s.AgentInstanceId ||
            r.ProtectionId == Guid.Empty || s.OperationId == Guid.Empty || s.CompanyId == Guid.Empty || s.ServerId == Guid.Empty ||
            s.ProjectId == Guid.Empty || s.BindingId == Guid.Empty || s.IncludeSchema ||
            !Regex.IsMatch(r.SourceContainerId ?? "", @"\A[0-9a-f]{64}\z") || r.SourcePort is < 1 or > 65535 ||
            !Regex.IsMatch(s.Image ?? "", @"\A(?:docker.io/library/)?postgres@sha256:[0-9a-f]{64}\z") || s.Major is not ("16" or "17") ||
            !Regex.IsMatch(s.Name ?? "", @"\A[a-z][a-z0-9_]{0,62}\z") ||
            (!inspect && !Regex.IsMatch(s.Password ?? "", @"\A[0-9a-fA-F]{64}\z")))
            return Results.Json(new { code = "remote_postgres.protection_invalid_target" }, statusCode: 400);
        if (!await WalGate.WaitAsync(0, ct)) return Results.Json(new { code = "remote_postgres.protection_busy" }, statusCode: 409);
        try
        {
            var name = "dunckops-pg-wal-" + r.ProtectionId.ToString("N");
            var volumeName = name + "-data";
            var labels = new Dictionary<string, string>
            {
                ["dunckops.remote-pg-wal"] = "1", ["pitr.company-id"] = s.CompanyId.ToString("D"),
                ["pitr.project-id"] = s.ProjectId.ToString("D"), ["dunckops.server-id"] = s.ServerId.ToString("D"),
                ["dunckops.binding-id"] = s.BindingId.ToString("D"), ["dunckops.agent-instance-id"] = s.AgentInstanceId.ToString("D"),
                ["pitr.provision-operation"] = s.OperationId.ToString("D"), ["dunckops.protection-id"] = r.ProtectionId.ToString("D"),
                ["dunckops.source-container"] = r.SourceContainerId!, ["dunckops.source-port"] = r.SourcePort.ToString(),
                ["dunckops.postgres-image"] = s.Image!, ["dunckops.postgres-major"] = s.Major!
            };
            var image = await d.Images.InspectImageAsync(s.Image, ct);
            if (image.Os != "linux" || image.Architecture != "amd64" || image.Config.Env?.Contains("PG_MAJOR=" + s.Major) != true ||
                image.Config.Volumes?.Count != 1 || !image.Config.Volumes.ContainsKey(BackupRoot)) throw new InvalidOperationException();
            if (!inspect)
            {
                var sourceResult = await RemotePostgresAsync(s, d, cfg, true, ct);
                if (sourceResult is not IValueHttpResult { Value: RemotePostgresAgentProof source } || source.ContainerId != r.SourceContainerId || source.Port != r.SourcePort)
                    throw new InvalidOperationException();
                var native = await RunRemotePostgresSqlAsync(d, source.ContainerId, s,
                    "SELECT json_build_object('systemIdentifier',(pg_control_system()).system_identifier::text,'timeline',(pg_control_checkpoint()).timeline_id," +
                    "'walSegmentBytes',pg_size_bytes(current_setting('wal_segment_size'))) WHERE current_setting('wal_level') IN ('replica','logical');", ct);
                var header = native is null ? null : JsonSerializer.Deserialize<WalHeader>(native, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                if (header is null || !Regex.IsMatch(header.SystemIdentifier, @"\A[0-9]{1,20}\z") || header.Timeline <= 0 || header.WalSegmentBytes is < 1048576 or > 67108864)
                    throw new InvalidOperationException();
                var containers = await d.Containers.ListContainersAsync(new() { All = true }, ct);
                var volumes = await d.Volumes.ListAsync(new(), ct);
                if (containers.Any(x => x.Names.Contains("/" + name)) || volumes.Volumes.Any(x => x.Name == volumeName)) throw new InvalidOperationException();
                await d.Volumes.CreateAsync(new() { Name = volumeName, Labels = labels, Driver = "local" }, ct);
                var created = await d.Containers.CreateContainerAsync(new()
                {
                    Name = name, Image = image.ID, User = "0:0", Labels = labels, OpenStdin = true, StdinOnce = true, AttachStdin = true,
                    Entrypoint = ["/bin/sh", "-c", WalBootstrap, "wal"], Cmd = [WalScript, JsonSerializer.Serialize(header, new JsonSerializerOptions(JsonSerializerDefaults.Web))],
                    HostConfig = new()
                    {
                        NetworkMode = "container:" + r.SourceContainerId, ReadonlyRootfs = true,
                        RestartPolicy = new() { Name = RestartPolicyKind.No }, LogConfig = new() { Type = "none" },
                        CapDrop = ["ALL"], CapAdd = ["CHOWN", "SETUID", "SETGID", "DAC_OVERRIDE", "FOWNER"], SecurityOpt = ["no-new-privileges:true"],
                        Mounts = [new() { Type = "volume", Source = volumeName, Target = BackupRoot, VolumeOptions = new() { NoCopy = true } }],
                        Tmpfs = new Dictionary<string, string> { ["/tmp"] = "rw,noexec,nosuid,size=16m" },
                        Memory = 256L * 1024 * 1024, NanoCPUs = 500_000_000, PidsLimit = 64
                    }
                }, ct);
                if (!await StartProtectedTargetAsync(d, created.ID, s.Password!, ct)) throw new InvalidOperationException();
            }
            var runtime = await d.Containers.InspectContainerAsync(name, ct);
            var volume = await d.Volumes.InspectAsync(volumeName, ct);
            if (runtime.Image != image.ID || runtime.Name != "/" + name || runtime.HostConfig.Privileged || !runtime.HostConfig.ReadonlyRootfs ||
                runtime.State.Paused || runtime.State.Restarting || runtime.HostConfig.NetworkMode != "container:" + r.SourceContainerId ||
                runtime.HostConfig.RestartPolicy.Name != RestartPolicyKind.No ||
                runtime.Config.Entrypoint?.SequenceEqual(["/bin/sh", "-c", WalBootstrap, "wal"]) != true ||
                runtime.Config.Cmd is not { Count: 2 } || runtime.Config.Cmd[0] != WalScript || volume.Driver != "local" || volume.Options?.Count > 0 ||
                labels.Any(x => !runtime.Config.Labels.TryGetValue(x.Key, out var v) || v != x.Value || volume.Labels is null || !volume.Labels.TryGetValue(x.Key, out var w) || w != x.Value) ||
                runtime.Mounts.Count(x => x.Type == "volume") != 1 ||
                !runtime.Mounts.Any(x => x.Type == "volume" && x.Name == volumeName && x.Destination == BackupRoot && x.RW) ||
                runtime.Mounts.Any(x => x.Type != "volume" && !(x.Type == "tmpfs" && x.Destination == "/tmp"))) throw new InvalidOperationException();
            var headerBytes = await ReadWalSmallFile(d, runtime.ID, BackupRoot + "/receiver-proof", 1024, ct);
            var metadata = JsonSerializer.Deserialize<WalHeader>(headerBytes, new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new InvalidOperationException();
            if (!Regex.IsMatch(metadata.SystemIdentifier, @"\A[0-9]{1,20}\z") || metadata.Timeline <= 0 || metadata.WalSegmentBytes is < 1048576 or > 67108864) throw new InvalidOperationException();
            if (stop && runtime.State.Running)
            {
                await d.Containers.StopContainerAsync(runtime.ID, new() { WaitBeforeKillSeconds = 15 }, ct);
                runtime = await d.Containers.InspectContainerAsync(runtime.ID, ct);
            }
            if (archive)
            {
                string container, path;
                if (r.BackupId is { } backup && backup != Guid.Empty)
                {
                    if (r.ArchiveId is null || r.ArchiveId == Guid.Empty || !Regex.IsMatch(r.BindingSha256 ?? "", @"\A[0-9a-f]{64}\z") || r.NativeName != backup.ToString("N")) throw new InvalidOperationException();
                    var proof = await RemotePostgresBackupAsync(new(backup, s, r.SourceContainerId!, r.SourcePort), d, cfg, true, ct);
                    if (proof is not IValueHttpResult value || value.Value is null) throw new InvalidOperationException();
                    var json = JsonSerializer.SerializeToElement(value.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                    if (!json.TryGetProperty("state", out var state) || state.GetString() != "completed" ||
                        json.GetProperty("manifestSha256").GetString() != r.BindingSha256) throw new InvalidOperationException();
                    container = json.GetProperty("runtimeContainerId").GetString()!;
                    var manifest = await ReadWalSmallFile(d, container, BackupRoot + "/base/backup_manifest", 4 * 1024 * 1024, ct);
                    if (Convert.ToHexStringLower(SHA256.HashData(manifest)) != r.BindingSha256) throw new InvalidOperationException();
                    if (!TryReadBackupManifest(manifest, out var manifestSystem, out _, out _, out _) || manifestSystem != metadata.SystemIdentifier)
                        throw new InvalidOperationException();
                    // One native verification helper per durable archive intent. Read-only backup mount,
                    // no network and no cleanup. An unknown result never authorizes another helper start.
                    var exportName = "dunckops-pg-export-" + r.ArchiveId.Value.ToString("N");
                    var existing = await d.Containers.ListContainersAsync(new() { All = true }, ct);
                    if (existing.Any(x => x.Names.Contains("/" + exportName))) throw new InvalidOperationException();
                    var exportLabels = new Dictionary<string, string>(labels)
                    {
                        ["dunckops.archive-id"] = r.ArchiveId.Value.ToString("D"), ["dunckops.backup-id"] = backup.ToString("D")
                    };
                    var verifier = await d.Containers.CreateContainerAsync(new()
                    {
                        Name = exportName, Image = image.ID, User = "postgres", Labels = exportLabels,
                        Entrypoint = ["/bin/sh", "-c", "set -eu; test \"$(sha256sum /var/lib/postgresql/data/base/backup_manifest | cut -d ' ' -f 1)\" = \"$1\"; exec pg_verifybackup --exit-on-error /var/lib/postgresql/data/base >/dev/null 2>&1", "verify"],
                        Cmd = [r.BindingSha256!],
                        HostConfig = new()
                        {
                            NetworkMode = "none", ReadonlyRootfs = true, RestartPolicy = new() { Name = RestartPolicyKind.No },
                            LogConfig = new() { Type = "none" }, CapDrop = ["ALL"], SecurityOpt = ["no-new-privileges:true"],
                            Mounts = [new() { Type = "volume", Source = "dunckops-pg-backup-" + backup.ToString("N") + "-data", Target = BackupRoot, ReadOnly = true, VolumeOptions = new() { NoCopy = true } }],
                            Memory = 256L * 1024 * 1024, NanoCPUs = 500_000_000, PidsLimit = 32
                        }
                    }, ct);
                    await d.Containers.StartContainerAsync(verifier.ID, new(), ct);
                    if ((await d.Containers.WaitContainerAsync(verifier.ID, ct)).StatusCode != 0) throw new InvalidOperationException();
                    path = BackupRoot + "/base";
                }
                else
                {
                    if (!Regex.IsMatch(r.NativeName ?? "", @"\A[0-9A-F]{24}\z") ||
                        !r.NativeName!.StartsWith(metadata.Timeline.ToString("X8"))) throw new InvalidOperationException();
                    container = runtime.ID; path = BackupRoot + "/wal/" + r.NativeName;
                }
                var data = await d.Containers.GetArchiveFromContainerAsync(container, new() { Path = path }, false, ct);
                if (r.BackupId is null && (data.Stat.Name != r.NativeName || data.Stat.Size != metadata.WalSegmentBytes || !string.IsNullOrEmpty(data.Stat.LinkTarget)))
                {
                    data.Stream.Dispose();
                    throw new InvalidOperationException();
                }
                return Results.Stream(async output =>
                {
                    using (data.Stream) await data.Stream.CopyToAsync(output, ct);
                }, "application/octet-stream");
            }
            var segments = Array.Empty<string>();
            if (runtime.State.Running)
            {
                var exec = await d.Exec.ExecCreateContainerAsync(runtime.ID, new() { AttachStdout = true, AttachStderr = true,
                    Cmd = ["/bin/sh", "-c", "find /var/lib/postgresql/data/wal -maxdepth 1 -type f -printf '%f\\n' | LC_ALL=C sort | head -n 64"] }, ct);
                using var output = await d.Exec.StartAndAttachContainerExecAsync(exec.ID, false, ct);
                var result = await output.ReadOutputToEndAsync(ct);
                if (result.stdout.Length > 8192 || (await d.Exec.InspectContainerExecAsync(exec.ID, ct)).ExitCode != 0) throw new InvalidOperationException();
                segments = result.stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(x => Regex.IsMatch(x, @"\A[0-9A-F]{24}\z") && x.StartsWith(metadata.Timeline.ToString("X8"))).ToArray();
            }
            return Results.Ok(new { r.ProtectionId, provisionId = s.OperationId, r.SourceContainerId,
                state = runtime.State.Running ? "collecting" : "stopped", runtimeContainerId = runtime.ID, volumeName,
                metadata.SystemIdentifier, metadata.Timeline, metadata.WalSegmentBytes, completedSegments = segments });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Results.Json(new { code = "remote_postgres.protection_reconciliation_required" }, statusCode: 409);
        }
        finally { WalGate.Release(); }
    }

    private static async Task<byte[]> ReadWalSmallFile(IDockerClient d, string container, string path, int max, CancellationToken ct)
    {
        var file = await d.Containers.GetArchiveFromContainerAsync(container, new() { Path = path }, false, ct);
        using var stream = file.Stream;
        using var reader = new TarReader(stream);
        var entry = await reader.GetNextEntryAsync(false, ct);
        if (entry is null || entry.Name != Path.GetFileName(path) || entry.Length is <= 0 || entry.Length > max ||
            entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) || entry.DataStream is null) throw new InvalidOperationException();
        var bytes = new byte[(int)entry.Length]; await entry.DataStream.ReadExactlyAsync(bytes, ct);
        if (await reader.GetNextEntryAsync(false, ct) is not null) throw new InvalidOperationException();
        return bytes;
    }

    internal static bool TryReadBackupManifest(byte[] manifest, out string systemId, out int timeline, out string startLsn, out string endLsn)
    {
        systemId = ""; timeline = 0; startLsn = ""; endLsn = "";
        var text = System.Text.Encoding.UTF8.GetString(manifest);
        if (text.Length == 0 || text.Length > 4 * 1024 * 1024) return false;
        if (text.TrimStart().StartsWith('{'))
        {
            using var document = JsonDocument.Parse(text);
            systemId = document.RootElement.GetProperty("System-Identifier").GetRawText().Trim('"');
            timeline = document.RootElement.TryGetProperty("Start-Timeline", out var tl) ? tl.GetInt32() : 0;
            startLsn = document.RootElement.TryGetProperty("Start-LSN", out var start) ? (start.GetString() ?? "").ToUpperInvariant() : "";
            endLsn = document.RootElement.TryGetProperty("End-LSN", out var end) ? (end.GetString() ?? "").ToUpperInvariant() : "";
        }
        else
        {
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim().Replace(":", " ", StringComparison.Ordinal);
                var space = line.IndexOf(' ');
                if (space <= 0) continue;
                var key = line[..space].Trim();
                var value = line[(space + 1)..].Trim();
                if (key == "System-Identifier" && systemId.Length == 0) systemId = value;
                else if (key == "Start-Timeline" && timeline == 0 && int.TryParse(value, out var parsed)) timeline = parsed;
                else if (key == "Start-LSN" && startLsn.Length == 0) startLsn = value.ToUpperInvariant();
                else if (key == "End-LSN") endLsn = value.ToUpperInvariant();
            }
        }
        return Regex.IsMatch(systemId, @"\A[0-9]{1,20}\z") && timeline > 0 &&
            Regex.IsMatch(startLsn, @"\A[0-9A-F]{1,8}/[0-9A-F]{1,8}\z") &&
            Regex.IsMatch(endLsn, @"\A[0-9A-F]{1,8}/[0-9A-F]{1,8}\z");
    }
}
