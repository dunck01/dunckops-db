using Docker.DotNet;
using Docker.DotNet.Models;
using Microsoft.AspNetCore.Mvc;
using System.Text.RegularExpressions;

internal static partial class EngineProvisioning
{
    private static async Task<IResult> FenceUnstartedWalAsync(WalRequest r, IDockerClient d, IConfiguration cfg, CancellationToken ct)
    {
        var s = r.Source;
        if (!RemotePostgresEnabled(cfg) || s is null || r.ProtectionId == Guid.Empty ||
            !Regex.IsMatch(s.Image ?? "", @"\A(?:docker.io/library/)?postgres@sha256:[0-9a-f]{64}\z"))
            return Results.Json(new { code = "remote_postgres.protection_invalid_target" }, statusCode: 400);
        if (!await WalGate.WaitAsync(0, ct)) return Results.Json(new { code = "remote_postgres.protection_busy" }, statusCode: 409);
        try
        {
            var name = "dunckops-pg-wal-" + r.ProtectionId.ToString("N");
            var volumeName = name + "-data";
            var image = await d.Images.InspectImageAsync(s.Image, ct);
            var containers = await d.Containers.ListContainersAsync(new() { All = true }, ct);
            if (!containers.Any(x => x.Names.Contains("/" + name)))
            {
                var volumes = await d.Volumes.ListAsync(new(), ct);
                if (volumes.Volumes?.Any(x => x.Name == volumeName) == true) throw new InvalidOperationException();
                await d.Containers.CreateContainerAsync(new()
                {
                    Name = name, Image = image.ID, User = "65534:65534",
                    Labels = new Dictionary<string, string>
                    {
                        ["dunckops.remote-pg-wal"] = "1", ["dunckops.wal-dispatch-fence"] = "1",
                        ["dunckops.protection-id"] = r.ProtectionId.ToString("D"),
                        ["pitr.company-id"] = s.CompanyId.ToString("D"), ["dunckops.server-id"] = s.ServerId.ToString("D"),
                        ["dunckops.binding-id"] = s.BindingId.ToString("D"), ["dunckops.agent-instance-id"] = s.AgentInstanceId.ToString("D")
                    },
                    Entrypoint = ["/bin/false"], Cmd = [],
                    HostConfig = new()
                    {
                        NetworkMode = "none", ReadonlyRootfs = true, RestartPolicy = new() { Name = RestartPolicyKind.No },
                        LogConfig = new() { Type = "none" }, CapDrop = ["ALL"], SecurityOpt = ["no-new-privileges:true"],
                        Tmpfs = new Dictionary<string, string> { [BackupRoot] = "rw,noexec,nosuid,size=1m" }
                    }
                }, ct);
            }
            var runtime = await d.Containers.InspectContainerAsync(name, ct);
            if (runtime.Config.Labels is null || !runtime.Config.Labels.TryGetValue("dunckops.wal-dispatch-fence", out var fence) || fence != "1" ||
                runtime.State.Status != "created" || runtime.State.Running || runtime.HostConfig.NetworkMode != "none" ||
                runtime.Config.Entrypoint?.SequenceEqual(["/bin/false"]) != true)
                throw new InvalidOperationException();
            return Results.Ok(new
            {
                r.ProtectionId, provisionId = s.OperationId, r.SourceContainerId, state = "failed",
                runtimeContainerId = runtime.ID, volumeName = "", systemIdentifier = "", timeline = 0, walSegmentBytes = 0L,
                completedSegments = Array.Empty<string>(), dispatchFenced = true
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Results.Json(new { code = "remote_postgres.protection_reconciliation_required" }, statusCode: 409);
        }
        finally { WalGate.Release(); }
    }

    private static async Task<IResult> ReadWalRangeAsync(WalRequest r, IDockerClient d, IConfiguration cfg, CancellationToken ct)
    {
        if (r.BackupId is null || r.BackupId == Guid.Empty) return Results.Json(new { code = "remote_postgres.protection_invalid_target" }, statusCode: 400);
        var name = "dunckops-pg-backup-" + r.BackupId.Value.ToString("N");
        try
        {
            var manifest = await ReadWalSmallFile(d, name, BackupRoot + "/base/backup_manifest", 4 * 1024 * 1024, ct);
            if (!TryReadBackupManifest(manifest, out _, out var timeline, out var startLsn, out var endLsn)) throw new InvalidOperationException();
            return Results.Ok(new { startLsn, endLsn, timeline });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Results.Json(new { code = "remote_postgres.protection_reconciliation_required" }, statusCode: 409);
        }
    }

    private static bool RemotePostgresEnabled(IConfiguration cfg) =>
        string.Equals(cfg["REMOTE_POSTGRES_BACKUPS_ENABLED"], "true", StringComparison.OrdinalIgnoreCase);
}
