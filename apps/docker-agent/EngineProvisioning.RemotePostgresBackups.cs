using Docker.DotNet;
using Docker.DotNet.Models;
using Microsoft.AspNetCore.Mvc;
using System.Formats.Tar;
using System.Text.Json;
using System.Text.RegularExpressions;

internal static partial class EngineProvisioning
{
    private sealed record RemotePostgresBackupRequest(Guid BackupId, RemotePostgresRequest Source, string SourceContainerId, int SourcePort)
    {
        public override string ToString() => nameof(RemotePostgresBackupRequest);
    }
    private sealed record BackupFileProof(string ManifestSha256, long SizeBytes, int FileCount);
    private static readonly SemaphoreSlim RemotePostgresBackupGate = new(1, 1);
    private const string BackupRoot = "/var/lib/postgresql/data";
    // Credentials exist only in attached stdin and process memory. Never log or persist replication credentials.
    private const string RemotePostgresBackupBootstrap = "set -eu; umask 077; IFS= read -r encoded; " +
        "PGPASSWORD=$(printf '%s' \"$encoded\" | base64 -d); unset encoded; export PGPASSWORD PGCONNECT_TIMEOUT=5; " +
        "chown postgres:postgres /var/lib/postgresql/data; chmod 700 /var/lib/postgresql/data; " +
        "exec gosu postgres timeout --signal=TERM --kill-after=10s 45m /bin/sh -c \"$1\" backup \"$2\"";
    private const string RemotePostgresBackupScript = "set -eu; umask 077; cd /var/lib/postgresql/data; " +
        "test ! -e base; test ! -e backup-proof; free=$(df -Pk . | awk 'NR==2 {print $4}'); " +
        "test \"$((free * 1024))\" -gt \"$(($1 * 2 + 2147483648))\"; " +
        "pg_basebackup -h 127.0.0.1 -p 5432 -U postgres --no-password --pgdata=base --format=plain " +
        "--wal-method=stream --no-slot --checkpoint=spread --manifest-checksums=SHA256 --no-clean --max-rate=64M & pid=$!; " +
        "unset PGPASSWORD; while kill -0 \"$pid\" 2>/dev/null; do free=$(df -Pk . | awk 'NR==2 {print $4}'); " +
        "if [ \"$((free * 1024))\" -lt 1073741824 ]; then kill -TERM \"$pid\"; wait \"$pid\"; exit 1; fi; sleep 2; done; wait \"$pid\"; " +
        "pg_verifybackup --exit-on-error base >/dev/null 2>&1; " +
        "hash=$(sha256sum base/backup_manifest | cut -d ' ' -f 1); bytes=$(du -sb base | cut -f 1); files=$(find base -type f | wc -l); " +
        "printf '{\"manifestSha256\":\"%s\",\"sizeBytes\":%s,\"fileCount\":%s}' \"$hash\" \"$bytes\" \"$files\" > backup-proof.tmp; " +
        "sync; mv backup-proof.tmp backup-proof; sync";

    private static void MapRemotePostgresBackups(WebApplication app)
    {
        app.MapPost("/api/remote-postgres/backups/start", (RemotePostgresBackupRequest r, IDockerClient d, IConfiguration c, CancellationToken ct) =>
            RemotePostgresBackupAsync(r, d, c, false, ct)).WithMetadata(new RequestSizeLimitAttribute(6144));
        app.MapPost("/api/remote-postgres/backups/inspect", (RemotePostgresBackupRequest r, IDockerClient d, IConfiguration c, CancellationToken ct) =>
            RemotePostgresBackupAsync(r, d, c, true, ct)).WithMetadata(new RequestSizeLimitAttribute(6144));
        app.MapPost("/api/remote-postgres/backups/fence-unstarted", (RemotePostgresBackupRequest r, IDockerClient d, IConfiguration c, CancellationToken ct) =>
            RemotePostgresBackupAsync(r, d, c, true, ct, fenceUnstarted: true)).WithMetadata(new RequestSizeLimitAttribute(6144));
    }

    private static async Task<IResult> RemotePostgresBackupAsync(RemotePostgresBackupRequest r, IDockerClient d,
        IConfiguration cfg, bool inspectOnly, CancellationToken requestCt, bool fenceUnstarted = false)
    {
        var s = r.Source;
        if (!bool.TryParse(cfg["REMOTE_POSTGRES_BACKUPS_ENABLED"], out var enabled) || !enabled)
            return Results.Json(new { code = "remote_postgres.backup_disabled" }, statusCode: 503);
        if (s is null || cfg["AGENT_KEY_FILE"] != AgentKeyFile.ExpectedPath ||
            !Guid.TryParse(cfg["AGENT_INSTANCE_ID"], out var identity) || identity == Guid.Empty || identity != s.AgentInstanceId ||
            r.BackupId == Guid.Empty || s.OperationId == Guid.Empty || s.CompanyId == Guid.Empty || s.ServerId == Guid.Empty ||
            s.ProjectId == Guid.Empty || s.BindingId == Guid.Empty || s.IncludeSchema ||
            !Regex.IsMatch(r.SourceContainerId ?? "", @"\A[0-9a-f]{64}\z") || r.SourcePort is < 1 or > 65535 ||
            !Regex.IsMatch(s.Image ?? "", @"\A(?:docker.io/library/)?postgres@sha256:[0-9a-f]{64}\z") || s.Major is not ("16" or "17") ||
            !Regex.IsMatch(s.Name ?? "", @"\A[a-z][a-z0-9_]{0,62}\z") || !inspectOnly && !Regex.IsMatch(s.Password ?? "", @"\A[0-9A-F]{64}\z"))
            return Results.Json(new { code = "remote_postgres.backup_invalid_target" }, statusCode: 400);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(requestCt);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        var ct = deadline.Token;
        if (!await RemotePostgresBackupGate.WaitAsync(0, ct)) return Results.Json(new { code = "remote_postgres.backup_busy" }, statusCode: 409);
        try
        {
            var name = "dunckops-pg-backup-" + r.BackupId.ToString("N");
            var volumeName = name + "-data";
            var labels = new Dictionary<string, string>
            {
                ["dunckops.remote-pg-backup"] = "1", ["pitr.engine"] = "postgresql", ["pitr.company-id"] = s.CompanyId.ToString("D"),
                ["pitr.project-id"] = s.ProjectId.ToString("D"), ["dunckops.server-id"] = s.ServerId.ToString("D"),
                ["dunckops.binding-id"] = s.BindingId.ToString("D"), ["dunckops.agent-instance-id"] = s.AgentInstanceId.ToString("D"),
                ["pitr.provision-operation"] = s.OperationId.ToString("D"), ["dunckops.backup-id"] = r.BackupId.ToString("D"),
                ["dunckops.backup-source-container"] = r.SourceContainerId!, ["dunckops.backup-source-port"] = r.SourcePort.ToString(),
                ["dunckops.postgres-image"] = s.Image!, ["dunckops.postgres-major"] = s.Major!
            };
            var image = await d.Images.InspectImageAsync(s.Image, ct); // Local only, never pull or substitute a runtime.
            if (image.Os != "linux" || image.Architecture != "amd64" || image.Config.Env?.Contains("PG_MAJOR=" + s.Major) != true ||
                image.Config.Volumes?.Count != 1 || !image.Config.Volumes.ContainsKey(BackupRoot)) throw new InvalidOperationException();
            if (fenceUnstarted)
            {
                var containers = await d.Containers.ListContainersAsync(new() { All = true }, ct);
                if (!containers.Any(x => x.Names.Contains("/" + name)))
                {
                    var volumes = await d.Volumes.ListAsync(new(), ct);
                    if (volumes.Volumes?.Any(x => x.Name == volumeName) == true) throw new InvalidOperationException();
                    // Atomic name reservation also fences a late /start already past its existence check:
                    // its CreateContainer must fail. Never start this marker or mount source/backup data.
                    var fenceLabels = new Dictionary<string, string>(labels) { ["dunckops.backup-dispatch-fence"] = "1" };
                    await d.Containers.CreateContainerAsync(new()
                    {
                        Name = name, Image = image.ID, User = "65534:65534", Labels = fenceLabels,
                        Entrypoint = ["/bin/false"], Cmd = [],
                        HostConfig = new()
                        {
                            NetworkMode = "none", ReadonlyRootfs = true,
                            RestartPolicy = new() { Name = RestartPolicyKind.No },
                            LogConfig = new() { Type = "none" }, CapDrop = ["ALL"],
                            SecurityOpt = ["no-new-privileges:true"],
                            // Shadow the image's VOLUME declaration; do not create an anonymous volume.
                            Tmpfs = new Dictionary<string, string> { [BackupRoot] = "rw,noexec,nosuid,size=1m" }
                        }
                    }, ct);
                }
            }
            if (!inspectOnly)
            {
                // Reuse the full existing source proof, including native TCP auth, labels, datadir, image and loopback.
                var sourceResult = await RemotePostgresAsync(s, d, cfg, true, ct);
                if (sourceResult is not IValueHttpResult { Value: RemotePostgresAgentProof source } || source.ContainerId != r.SourceContainerId || source.Port != r.SourcePort)
                    throw new InvalidOperationException();
                var preflight = await RunRemotePostgresSqlAsync(d, source.ContainerId, s,
                    "SELECT (SELECT count(*) FROM pg_catalog.pg_tablespace WHERE spcname NOT IN ('pg_default','pg_global')) || ':' || sum(pg_database_size(oid))::bigint FROM pg_catalog.pg_database;", ct);
                var parts = preflight?.Split(':');
                if (parts is not { Length: 2 } || parts[0] != "0" || !long.TryParse(parts[1], out var sourceBytes) || sourceBytes <= 0 || sourceBytes > long.MaxValue / 4)
                    throw new InvalidOperationException();
                var volumes = await d.Volumes.ListAsync(new(), ct);
                var containers = await d.Containers.ListContainersAsync(new() { All = true }, ct);
                if (volumes.Volumes?.Any(x => x.Name == volumeName) == true || containers.Any(x => x.Names.Contains("/" + name)) ||
                    containers.Any(x => x.State == "running" && x.Labels.TryGetValue("dunckops.remote-pg-backup", out var v) && v == "1" &&
                        x.Labels.TryGetValue("dunckops.backup-source-container", out var sourceId) && sourceId == r.SourceContainerId)) throw new InvalidOperationException();
                // Volume creation is also a persistent dispatch fence. Existing evidence never authorizes a new start.
                await d.Volumes.CreateAsync(new() { Name = volumeName, Driver = "local", Labels = labels }, ct);
                var created = await d.Containers.CreateContainerAsync(new()
                {
                    Name = name, Image = image.ID, User = "0:0", Labels = labels, OpenStdin = true, StdinOnce = true, AttachStdin = true,
                    Entrypoint = ["/bin/sh", "-c", RemotePostgresBackupBootstrap, "backup"],
                    Cmd = [RemotePostgresBackupScript, sourceBytes.ToString(System.Globalization.CultureInfo.InvariantCulture)],
                    HostConfig = new()
                    {
                        NetworkMode = "container:" + r.SourceContainerId, ReadonlyRootfs = true,
                        RestartPolicy = new() { Name = RestartPolicyKind.No }, LogConfig = new() { Type = "none" },
                        SecurityOpt = ["no-new-privileges:true"], CapDrop = ["ALL"], CapAdd = ["CHOWN", "SETUID", "SETGID", "DAC_OVERRIDE", "FOWNER"],
                        Tmpfs = new Dictionary<string, string> { ["/tmp"] = "rw,noexec,nosuid,size=16m" },
                        Mounts = [new() { Type = "volume", Source = volumeName, Target = BackupRoot, VolumeOptions = new() { NoCopy = true } }],
                        Memory = 512L * 1024 * 1024, NanoCPUs = 1_000_000_000, PidsLimit = 64
                    }
                }, ct);
                if (!await StartProtectedTargetAsync(d, created.ID, s.Password!, ct)) throw new InvalidOperationException();
            }
            var runtime = await d.Containers.InspectContainerAsync(name, ct);
            if (runtime.Config.Labels.TryGetValue("dunckops.backup-dispatch-fence", out var fence) && fence == "1")
            {
                var volumes = await d.Volumes.ListAsync(new(), ct);
                if (runtime.Name != "/" + name || runtime.Image != image.ID || runtime.State.Status != "created" ||
                    runtime.State.Running || runtime.State.Paused || runtime.State.Restarting || runtime.HostConfig.Privileged ||
                    runtime.HostConfig.NetworkMode != "none" || !runtime.HostConfig.ReadonlyRootfs ||
                    runtime.HostConfig.RestartPolicy.Name != RestartPolicyKind.No ||
                    runtime.Config.Entrypoint?.SequenceEqual(["/bin/false"]) != true || runtime.Config.Cmd?.Count > 0 ||
                    runtime.Mounts.Any(x => x.Type != "tmpfs" || x.Destination != BackupRoot) ||
                    labels.Any(x => !runtime.Config.Labels.TryGetValue(x.Key, out var v) || v != x.Value) ||
                    volumes.Volumes?.Any(x => x.Name == volumeName) == true) throw new InvalidOperationException();
                return Results.Ok(new { r.BackupId, provisionId = s.OperationId, r.SourceContainerId, state = "failed",
                    runtimeContainerId = runtime.ID, volumeName, dispatchFenced = true });
            }
            if (fenceUnstarted) throw new InvalidOperationException(); // Existing real helper is never cancelled.
            var volume = await d.Volumes.InspectAsync(volumeName, ct);
            if (runtime.Name != "/" + name || runtime.Image != image.ID || runtime.State.Paused || runtime.State.Restarting || runtime.HostConfig.Privileged || !runtime.HostConfig.ReadonlyRootfs ||
                runtime.HostConfig.NetworkMode != "container:" + r.SourceContainerId || runtime.HostConfig.RestartPolicy.Name != RestartPolicyKind.No ||
                runtime.Config.Entrypoint?.SequenceEqual(["/bin/sh", "-c", RemotePostgresBackupBootstrap, "backup"]) != true ||
                runtime.Config.Cmd is not { Count: 2 } || runtime.Config.Cmd[0] != RemotePostgresBackupScript ||
                labels.Any(x => !runtime.Config.Labels.TryGetValue(x.Key, out var v) || v != x.Value) ||
                volume.Driver != "local" || volume.Options?.Count > 0 || labels.Any(x => volume.Labels is null || !volume.Labels.TryGetValue(x.Key, out var v) || v != x.Value) ||
                runtime.Mounts.Count(x => x.Type == "volume") != 1 || !runtime.Mounts.Any(x => x.Type == "volume" && x.Name == volumeName && x.Destination == BackupRoot && x.RW) ||
                runtime.Mounts.Any(x => x.Type != "volume" && !(x.Type == "tmpfs" && x.Destination == "/tmp"))) throw new InvalidOperationException();
            var state = "running";
            BackupFileProof? proof = null;
            if (!runtime.State.Running)
            {
                if (runtime.State.Status != "exited" || runtime.State.OOMKilled || runtime.State.Dead) throw new InvalidOperationException();
                state = runtime.State.ExitCode == 0 ? "completed" : "failed";
                if (state == "completed") proof = await ReadBackupFileProofAsync(d, runtime.ID, ct) ?? throw new InvalidOperationException();
            }
            return Results.Ok(new { r.BackupId, provisionId = s.OperationId, r.SourceContainerId, state,
                runtimeContainerId = runtime.ID, volumeName, proof?.ManifestSha256, proof?.SizeBytes, proof?.FileCount });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Results.Json(new { code = "remote_postgres.backup_reconciliation_required" }, statusCode: 409);
        }
        finally { RemotePostgresBackupGate.Release(); }
    }

    private static async Task<BackupFileProof?> ReadBackupFileProofAsync(IDockerClient d, string id, CancellationToken ct)
    {
        var archive = await d.Containers.GetArchiveFromContainerAsync(id, new() { Path = BackupRoot + "/backup-proof" }, false, ct);
        using var stream = archive.Stream;
        using var tar = new MemoryStream();
        var buffer = new byte[4096];
        int n;
        while ((n = await stream.ReadAsync(buffer, ct)) > 0)
        {
            if (tar.Length + n > 16384) return null;
            tar.Write(buffer, 0, n);
        }
        tar.Position = 0;
        using var reader = new TarReader(tar);
        var entry = await reader.GetNextEntryAsync(false, ct);
        if (entry is null || entry.Name != "backup-proof" || entry.Length is <= 0 or > 1024 ||
            entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) || entry.DataStream is null) return null;
        var proof = await JsonSerializer.DeserializeAsync<BackupFileProof>(entry.DataStream, new JsonSerializerOptions(JsonSerializerDefaults.Web), ct);
        return await reader.GetNextEntryAsync(false, ct) is null && proof is not null &&
            Regex.IsMatch(proof.ManifestSha256 ?? "", @"\A[0-9a-f]{64}\z") && proof.SizeBytes > 0 && proof.FileCount > 0 ? proof : null;
    }
}
