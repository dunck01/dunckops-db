using Docker.DotNet;
using Docker.DotNet.Models;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using System.Text.RegularExpressions;

internal static partial class EngineProvisioning
{
    private sealed record RecoveryRequest(Guid RecoveryId, Guid ProtectionId, Guid BackupId, Guid ArchiveId, string TargetName,
        string? RecoveryTargetLsn, string Mode, string? ExpectedManifestSha256, RemotePostgresRequest Source, string? NewPassword);
    private static readonly SemaphoreSlim RecoveryGate = new(1, 1);
    private const string RecoveryCopyScript =
        "set -eu; umask 077; test -d /stage/base; pg_verifybackup --exit-on-error /stage/base >/dev/null; " +
        "test \"$(sha256sum /stage/base/backup_manifest | cut -d ' ' -f 1)\" = \"$1\"; " +
        "rm -rf /var/lib/postgresql/data/* /var/lib/postgresql/data/.[!.]*; cp -a /stage/base/. /var/lib/postgresql/data/; " +
        "chmod -R a+rX /stage; if [ -d /stage/wal ]; then mkdir -p /var/lib/postgresql/data/pg_wal; cp -a /stage/wal/. /var/lib/postgresql/data/pg_wal/; fi; " +
        "chown -R postgres:postgres /var/lib/postgresql/data; chmod 700 /var/lib/postgresql/data; " +
        "rm -f /var/lib/postgresql/data/standby.signal /var/lib/postgresql/data/recovery.signal; " +
        "if [ \"$3\" = standby ]; then touch /var/lib/postgresql/data/standby.signal; " +
        "printf '%s\\n' 'hot_standby = on' \"restore_command = 'test -f /var/lib/postgresql/wal-archive/wal/%f && cp /var/lib/postgresql/wal-archive/wal/%f %p'\" >> /var/lib/postgresql/data/postgresql.auto.conf; " +
        "else touch /var/lib/postgresql/data/recovery.signal; " +
        "if [ \"$2\" != - ]; then printf '%s\\n' \"recovery_target_lsn = '$2'\" 'recovery_target_action = promote' \"recovery_target_timeline = 'current'\" >> /var/lib/postgresql/data/postgresql.auto.conf; " +
        "else printf '%s\\n' 'recovery_target_action = promote' >> /var/lib/postgresql/data/postgresql.auto.conf; fi; fi";

    private static void MapRemotePostgresRecovery(WebApplication app)
    {
        app.MapPost("/api/remote-postgres/recoveries/prepare", (RecoveryRequest r, IDockerClient d, IConfiguration c, CancellationToken ct) =>
            RecoveryAsync(r, d, c, "prepare", ct)).WithMetadata(new RequestSizeLimitAttribute(8192));
        app.MapPost("/api/remote-postgres/recoveries/stage", async (HttpRequest request, IDockerClient d, IConfiguration c, CancellationToken ct) =>
        {
            var feature = request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (feature is not null) feature.MaxRequestBodySize = 513L * 1024 * 1024;
            return await StageRecoveryAsync(request, d, c, ct);
        }).WithMetadata(new RequestSizeLimitAttribute(513 * 1024 * 1024));
        app.MapPost("/api/remote-postgres/recoveries/start", (RecoveryRequest r, IDockerClient d, IConfiguration c, CancellationToken ct) =>
            RecoveryAsync(r, d, c, "start", ct)).WithMetadata(new RequestSizeLimitAttribute(8192));
        app.MapPost("/api/remote-postgres/recoveries/inspect", (RecoveryRequest r, IDockerClient d, IConfiguration c, CancellationToken ct) =>
            RecoveryAsync(r, d, c, "inspect", ct)).WithMetadata(new RequestSizeLimitAttribute(8192));
        app.MapPost("/api/remote-postgres/recoveries/promote", (RecoveryRequest r, IDockerClient d, IConfiguration c, CancellationToken ct) =>
            RecoveryAsync(r, d, c, "promote", ct)).WithMetadata(new RequestSizeLimitAttribute(8192));
    }

    private static bool RecoveryIdentity(RecoveryRequest r, IConfiguration cfg)
    {
        var s = r.Source;
        return s is not null && string.Equals(cfg["REMOTE_POSTGRES_BACKUPS_ENABLED"], "true", StringComparison.OrdinalIgnoreCase) &&
            r.RecoveryId != Guid.Empty && r.ProtectionId != Guid.Empty && r.BackupId != Guid.Empty && r.ArchiveId != Guid.Empty &&
            Regex.IsMatch(r.TargetName ?? "", @"\A[a-z][a-z0-9_]{0,62}\z") && r.TargetName != s.Name &&
            Regex.IsMatch(s.Image ?? "", @"\A(?:docker.io/library/)?postgres@sha256:[0-9a-f]{64}\z") && s.Major == "17" &&
            (r.RecoveryTargetLsn is null || Regex.IsMatch(r.RecoveryTargetLsn, @"\A[0-9A-F]{1,8}/[0-9A-F]{1,8}\z")) &&
            (r.ExpectedManifestSha256 is null || Regex.IsMatch(r.ExpectedManifestSha256, @"\A[0-9a-f]{64}\z")) &&
            r.Mode is "recovery" or "standby";
    }

    private static async Task<IResult> RecoveryAsync(RecoveryRequest r, IDockerClient d, IConfiguration cfg, string action, CancellationToken ct)
    {
        if (!RecoveryIdentity(r, cfg)) return Results.Json(new { code = "remote_postgres.recovery_invalid_target" }, statusCode: 400);
        if (!await RecoveryGate.WaitAsync(0, ct)) return Results.Json(new { code = "remote_postgres.recovery_busy" }, statusCode: 409);
        try
        {
            var prefix = r.Mode == "standby" ? "dunckops-pg-standby-" : "dunckops-pg-recovery-";
            var name = prefix + r.RecoveryId.ToString("N");
            var volume = name + "-data";
            var stage = name + "-stage";
            var holder = name + "-hold";
            var helper = name + "-helper";
            var labels = new Dictionary<string, string>
            {
                ["dunckops.remote-pg-recovery"] = "1", ["dunckops.recovery-mode"] = r.Mode,
                ["pitr.company-id"] = r.Source.CompanyId.ToString("D"), ["pitr.project-id"] = r.Source.ProjectId.ToString("D"),
                ["dunckops.server-id"] = r.Source.ServerId.ToString("D"), ["dunckops.binding-id"] = r.Source.BindingId.ToString("D"),
                ["dunckops.agent-instance-id"] = r.Source.AgentInstanceId.ToString("D"),
                ["pitr.provision-operation"] = r.Source.OperationId.ToString("D"), ["dunckops.recovery-id"] = r.RecoveryId.ToString("D"),
                ["dunckops.protection-id"] = r.ProtectionId.ToString("D"), ["dunckops.backup-id"] = r.BackupId.ToString("D"),
                ["dunckops.archive-id"] = r.ArchiveId.ToString("D"), ["dunckops.postgres-name"] = r.TargetName,
                ["dunckops.postgres-image"] = r.Source.Image!, ["dunckops.postgres-major"] = r.Source.Major!
            };
            var image = await d.Images.InspectImageAsync(r.Source.Image, ct);
            if (action == "prepare")
            {
                var volumes = await d.Volumes.ListAsync(new(), ct);
                if (volumes.Volumes?.Any(x => x.Name == stage) != true)
                    await d.Volumes.CreateAsync(new() { Name = stage, Driver = "local", Labels = labels }, ct);
                if (volumes.Volumes?.Any(x => x.Name == volume) != true)
                    await d.Volumes.CreateAsync(new() { Name = volume, Driver = "local", Labels = labels }, ct);
                var containers = await d.Containers.ListContainersAsync(new() { All = true }, ct);
                if (!containers.Any(x => x.Names.Contains("/" + holder)))
                {
                    var created = await d.Containers.CreateContainerAsync(new()
                    {
                        Name = holder, Image = image.ID, User = "0:0", Labels = labels, Entrypoint = ["/bin/sh", "-c", "mkdir -p /stage/wal /stage/base; sync"],
                        HostConfig = new()
                        {
                            NetworkMode = "none", RestartPolicy = new() { Name = RestartPolicyKind.No }, LogConfig = new() { Type = "none" },
                            SecurityOpt = ["no-new-privileges:true"],
                            Mounts = [new() { Type = "volume", Source = stage, Target = "/stage", VolumeOptions = new() { NoCopy = true } }]
                        }
                    }, ct);
                    await d.Containers.StartContainerAsync(created.ID, new(), ct);
                    if ((await d.Containers.WaitContainerAsync(created.ID, ct)).StatusCode != 0) throw new InvalidOperationException();
                }
                return Results.Ok(new { state = "prepared", targetVolumeName = volume });
            }
            if (action == "start")
            {
                var containers = await d.Containers.ListContainersAsync(new() { All = true }, ct);
                if (containers.Any(x => x.Names.Contains("/" + name))) return await InspectRecovery(d, r, name, ct);
                if (!Regex.IsMatch(r.Source.Password ?? "", @"\A[0-9a-fA-F]{64}\z") || !Regex.IsMatch(r.NewPassword ?? "", @"\A[0-9A-F]{64}\z") ||
                    !Regex.IsMatch(r.ExpectedManifestSha256 ?? "", @"\A[0-9a-f]{64}\z"))
                    throw new InvalidOperationException();
                var helperItem = containers.FirstOrDefault(x => x.Names.Contains("/" + helper));
                if (helperItem is { State: "running" })
                {
                    if ((await d.Containers.WaitContainerAsync(helperItem.ID, ct)).StatusCode != 0) throw new InvalidOperationException();
                }
                else if (helperItem is null)
                {
                var createdHelper = await d.Containers.CreateContainerAsync(new()
                {
                    Name = helper, Image = image.ID, User = "0:0", Labels = labels,
                    Entrypoint = ["/bin/sh", "-c", RecoveryCopyScript, "copy"],
                    Cmd = [r.ExpectedManifestSha256 ?? "", r.RecoveryTargetLsn ?? "-", r.Mode],
                    HostConfig = new()
                    {
                        NetworkMode = "none", RestartPolicy = new() { Name = RestartPolicyKind.No }, LogConfig = new() { Type = "none" },
                        SecurityOpt = ["no-new-privileges:true"],
                        Mounts =
                        [
                            new() { Type = "volume", Source = stage, Target = "/stage", ReadOnly = false, VolumeOptions = new() { NoCopy = true } },
                            new() { Type = "volume", Source = volume, Target = BackupRoot, VolumeOptions = new() { NoCopy = true } }
                        ]
                    }
                }, ct);
                await d.Containers.StartContainerAsync(createdHelper.ID, new(), ct);
                if ((await d.Containers.WaitContainerAsync(createdHelper.ID, ct)).StatusCode != 0) throw new InvalidOperationException();
                }
                else
                {
                    var helperRuntime = await d.Containers.InspectContainerAsync(helperItem.ID, ct);
                    if (helperRuntime.State.ExitCode != 0) throw new InvalidOperationException();
                }
                var cluster = await d.Containers.CreateContainerAsync(new()
                {
                    Name = name, Image = image.ID, Labels = labels,
                    Env = ["POSTGRES_USER=postgres"], Entrypoint = ["/bin/sh", "-c", RestoreBootstrap], Cmd = [],
                    ExposedPorts = new Dictionary<string, EmptyStruct> { ["5432/tcp"] = default },
                    HostConfig = new()
                    {
                        NetworkMode = "bridge", RestartPolicy = new() { Name = RestartPolicyKind.UnlessStopped },
                        SecurityOpt = ["no-new-privileges:true"], LogConfig = new() { Type = "none" },
                        Mounts =
                        [
                            new() { Type = "volume", Source = volume, Target = BackupRoot, VolumeOptions = new() { NoCopy = true } },
                            new() { Type = "volume", Source = stage, Target = "/var/lib/postgresql/wal-archive", ReadOnly = true, VolumeOptions = new() { NoCopy = true } }
                        ],
                        PortBindings = new Dictionary<string, IList<PortBinding>> { ["5432/tcp"] = [new() { HostIP = "127.0.0.1", HostPort = "" }] }
                    }
                }, ct);
                await d.Containers.StartContainerAsync(cluster.ID, new(), ct);
                var ready = false;
                var deadline = DateTime.UtcNow.AddSeconds(90);
                var sourceReq = new RemotePostgresRequest(r.Source.CompanyId, r.Source.ProjectId, r.Source.ServerId, r.Source.BindingId,
                    r.Source.AgentInstanceId, r.Source.OperationId, "postgres", r.Source.Image!, r.Source.Major!, r.Source.Password!);
                while (DateTime.UtcNow < deadline)
                {
                    if ((await RunRemotePostgresSqlAsync(d, cluster.ID, sourceReq, "SELECT 1;", ct))?.Trim() == "1") { ready = true; break; }
                    await Task.Delay(500, ct);
                }
                if (!ready) throw new InvalidOperationException();
                var altered = await RunRemotePostgresWriteSqlAsync(d, cluster.ID, sourceReq, $"ALTER USER postgres WITH PASSWORD '{r.NewPassword}';", ct);
                if (altered is null) throw new InvalidOperationException();
                return await InspectRecovery(d, r, name, ct);
            }
            if (action == "promote")
            {
                if (r.Mode != "standby") throw new InvalidOperationException();
                var runtime = await d.Containers.InspectContainerAsync(name, ct);
                var req = new RemotePostgresRequest(r.Source.CompanyId, r.Source.ProjectId, r.Source.ServerId, r.Source.BindingId,
                    r.Source.AgentInstanceId, r.Source.OperationId, "postgres", r.Source.Image!, r.Source.Major!, r.NewPassword!);
                var promoted = await RunRemotePostgresSqlAsync(d, runtime.ID, req, "SELECT pg_promote(wait => true)::text;", ct);
                if (promoted?.Trim() is not ("t" or "true")) throw new InvalidOperationException();
                return await InspectRecovery(d, r, name, ct);
            }
            return await InspectRecovery(d, r, name, ct);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Results.Json(new { code = "remote_postgres.recovery_reconciliation_required" }, statusCode: 409);
        }
        finally { RecoveryGate.Release(); }
    }

    private static async Task<IResult> InspectRecovery(IDockerClient d, RecoveryRequest r, string name, CancellationToken ct)
    {
        var runtime = await d.Containers.InspectContainerAsync(name, ct);
        var port = runtime.NetworkSettings.Ports.TryGetValue("5432/tcp", out var bindings) ? bindings?.FirstOrDefault()?.HostPort : null;
        var req = new RemotePostgresRequest(r.Source.CompanyId, r.Source.ProjectId, r.Source.ServerId, r.Source.BindingId,
            r.Source.AgentInstanceId, r.Source.OperationId, "postgres", r.Source.Image!, r.Source.Major!, r.NewPassword ?? "");
        var replay = string.IsNullOrEmpty(r.NewPassword) ? null : await RunRemotePostgresSqlAsync(d, runtime.ID, req,
            "SELECT CASE WHEN pg_is_in_recovery() THEN 'replaying' ELSE 'ready' END || ':' || COALESCE(pg_last_wal_replay_lsn()::text, pg_current_wal_lsn()::text);", ct);
        var parts = replay?.Split(':');
        var ready = parts is { Length: 2 } && Regex.IsMatch(parts[1], @"\A[0-9A-F]+/[0-9A-F]+\z");
        var state = !runtime.State.Running ? "reconciliation_required" : parts?[0] == "replaying" ? "replaying" : ready ? r.Mode == "standby" && parts?[0] == "ready" ? "promoted" : "completed" : "running";
        return Results.Ok(new { state, targetContainerId = runtime.ID, targetPort = int.TryParse(port, out var parsed) ? parsed : 0,
            targetVolumeName = name + "-data", replayLsn = ready ? parts![1] : "" });
    }

    private static async Task<IResult> StageRecoveryAsync(HttpRequest request, IDockerClient d, IConfiguration cfg, CancellationToken ct)
    {
        if (!request.Headers.TryGetValue("X-Recovery-Id", out var idText) || !Guid.TryParse(idText, out var id) ||
            !request.Headers.TryGetValue("X-Recovery-Mode", out var mode) || mode.ToString() is not ("recovery" or "standby") ||
            !request.Headers.TryGetValue("X-Recovery-Kind", out var kind) || kind.ToString() is not ("base" or "wal"))
            return Results.Json(new { code = "remote_postgres.recovery_invalid_target" }, statusCode: 400);
        var prefix = mode.ToString() == "standby" ? "dunckops-pg-standby-" : "dunckops-pg-recovery-";
        var holderName = prefix + id.ToString("N") + "-hold";
        var holder = await d.Containers.InspectContainerAsync(holderName, ct);
        if (holder.Config.Labels is null || !holder.Config.Labels.TryGetValue("dunckops.recovery-id", out var label) || label != id.ToString("D"))
            return Results.Json(new { code = "remote_postgres.recovery_invalid_target" }, statusCode: 400);
        var destination = kind.ToString() == "base" ? "/stage" : "/stage/wal";
        await d.Containers.ExtractArchiveToContainerAsync(holder.ID, new() { Path = destination }, request.Body, ct);
        return Results.Ok(new { staged = true });
    }
}
