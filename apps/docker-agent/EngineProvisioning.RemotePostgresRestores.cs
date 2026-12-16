using Docker.DotNet;
using Docker.DotNet.Models;
using Microsoft.AspNetCore.Mvc;
using System.Formats.Tar;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

internal static partial class EngineProvisioning
{
    private sealed record RemotePostgresRestoreRequest(
        Guid RestoreId,
        Guid BackupId,
        string TargetName,
        string NewTargetPassword,
        string ExpectedManifestSha256,
        int? ExpectedFixtureCount,
        string? ExpectedFixtureChecksumMd5,
        RemotePostgresRequest Source)
    {
        public override string ToString() => nameof(RemotePostgresRestoreRequest);
    }

    private sealed record RestoreFileProof(string VerifiedManifestSha256, long RestoredBytes, int RestoredFileCount);

    private static readonly SemaphoreSlim RemotePostgresRestoreGate = new(1, 1);
    private const string RestoreRoot = "/var/lib/postgresql/data";

    private const string RestoreCopyScript = "set -eu; umask 077; " +
        "test -d /backup/base; " +
        "test -f /backup/base/backup_manifest; " +
        "pg_verifybackup --exit-on-error /backup/base >/dev/null 2>&1; " +
        "hash=$(sha256sum /backup/base/backup_manifest | cut -d ' ' -f 1); " +
        "test \"$hash\" = \"$1\"; " +
        "bytes=$(du -sb /backup/base | cut -f 1); " +
        "files=$(find /backup/base -type f | wc -l); " +
        "cp -a /backup/base/. /var/lib/postgresql/data/; " +
        "chown -R postgres:postgres /var/lib/postgresql/data; " +
        "chmod 700 /var/lib/postgresql/data; " +
        "printf '{\"verifiedManifestSha256\":\"%s\",\"restoredBytes\":%s,\"restoredFileCount\":%s}' \"$hash\" \"$bytes\" \"$files\" > /var/lib/postgresql/data/restore-proof.tmp; " +
        "sync; mv /var/lib/postgresql/data/restore-proof.tmp /var/lib/postgresql/data/restore-proof; sync";

    private const string RestoreBootstrap = "set -eu; umask 077; " +
        "chown -R postgres:postgres /var/lib/postgresql/data; " +
        "chmod 700 /var/lib/postgresql/data; " +
        "exec /usr/local/bin/docker-entrypoint.sh postgres";

    private static void MapRemotePostgresRestores(WebApplication app)
    {
        app.MapPost("/api/remote-postgres/restores/start", (RemotePostgresRestoreRequest r, IDockerClient d, IConfiguration c, CancellationToken ct) =>
            RemotePostgresRestoreAsync(r, d, c, false, ct)).WithMetadata(new RequestSizeLimitAttribute(8192));
        app.MapPost("/api/remote-postgres/restores/inspect", (RemotePostgresRestoreRequest r, IDockerClient d, IConfiguration c, CancellationToken ct) =>
            RemotePostgresRestoreAsync(r, d, c, true, ct)).WithMetadata(new RequestSizeLimitAttribute(8192));
    }

    private static async Task<IResult> RemotePostgresRestoreAsync(RemotePostgresRestoreRequest r, IDockerClient d,
        IConfiguration cfg, bool inspectOnly, CancellationToken requestCt)
    {
        var s = r.Source;
        if (!bool.TryParse(cfg["REMOTE_POSTGRES_BACKUPS_ENABLED"], out var enabled) || !enabled)
            return Results.Json(new { code = "remote_postgres.restore_disabled" }, statusCode: 503);

        if (s is null || cfg["AGENT_KEY_FILE"] != AgentKeyFile.ExpectedPath ||
            !Guid.TryParse(cfg["AGENT_INSTANCE_ID"], out var identity) || identity == Guid.Empty || identity != s.AgentInstanceId ||
            r.RestoreId == Guid.Empty || r.BackupId == Guid.Empty || s.OperationId == Guid.Empty || s.CompanyId == Guid.Empty ||
            s.ServerId == Guid.Empty || s.ProjectId == Guid.Empty || s.BindingId == Guid.Empty ||
            !Regex.IsMatch(r.TargetName ?? "", @"\A[a-z][a-z0-9_]{0,62}\z") ||
            (!inspectOnly && !Regex.IsMatch(r.NewTargetPassword ?? "", @"\A[0-9a-fA-F]{64}\z")) ||
            !Regex.IsMatch(r.NewTargetPassword ?? "", @"\A[0-9a-fA-F]{64}\z") ||
            !Regex.IsMatch(r.ExpectedManifestSha256 ?? "", @"\A[0-9a-f]{64}\z") ||
            r.ExpectedFixtureCount is null or <= 0 ||
            !Regex.IsMatch(r.ExpectedFixtureChecksumMd5 ?? "", @"\A[0-9a-f]{32}\z") ||
            !Regex.IsMatch(s.Image ?? "", @"\A(?:docker.io/library/)?postgres@sha256:[0-9a-f]{64}\z") || s.Major is not ("16" or "17") ||
            !Regex.IsMatch(s.Name ?? "", @"\A[a-z][a-z0-9_]{0,62}\z") ||
            (!inspectOnly && !Regex.IsMatch(s.Password ?? "", @"\A[0-9a-fA-F]{64}\z")))
        {
            Console.WriteLine($"[agent-restore-rejected-400] sIsNull={s is null} targetName={r?.TargetName} newPwdLen={r?.NewTargetPassword?.Length} manifestLen={r?.ExpectedManifestSha256?.Length} srcPwdLen={s?.Password?.Length}");
            return Results.Json(new { code = "remote_postgres.restore_invalid_target" }, statusCode: 400);
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(requestCt);
        deadline.CancelAfter(TimeSpan.FromSeconds(inspectOnly ? 35 : 75));
        var ct = deadline.Token;

        if (!await RemotePostgresRestoreGate.WaitAsync(0, ct))
            return Results.Json(new { code = "remote_postgres.restore_busy" }, statusCode: 409);

        try
        {
            var name = "dunckops-pg-restore-" + r.RestoreId.ToString("N");
            var volumeName = name + "-data";
            var backupVolumeName = "dunckops-pg-backup-" + r.BackupId.ToString("N") + "-data";
            var helperName = "dunckops-pg-restore-helper-" + r.RestoreId.ToString("N");

            var labels = new Dictionary<string, string>
            {
                ["dunckops.remote-pg-restore"] = "1",
                ["pitr.engine"] = "postgresql",
                ["pitr.company-id"] = s.CompanyId.ToString("D"),
                ["pitr.project-id"] = s.ProjectId.ToString("D"),
                ["dunckops.server-id"] = s.ServerId.ToString("D"),
                ["dunckops.binding-id"] = s.BindingId.ToString("D"),
                ["dunckops.agent-instance-id"] = s.AgentInstanceId.ToString("D"),
                ["pitr.provision-operation"] = s.OperationId.ToString("D"),
                ["dunckops.restore-id"] = r.RestoreId.ToString("D"),
                ["dunckops.backup-id"] = r.BackupId.ToString("D"),
                ["dunckops.postgres-name"] = r.TargetName!,
                ["dunckops.postgres-image"] = s.Image!,
                ["dunckops.postgres-major"] = s.Major!
            };

            var image = await d.Images.InspectImageAsync(s.Image, ct);
            if (image.Os != "linux" || image.Architecture != "amd64" || image.Config.Env?.Contains("PG_MAJOR=" + s.Major) != true ||
                image.Config.Volumes?.Count != 1 || !image.Config.Volumes.ContainsKey(RestoreRoot))
                throw new InvalidOperationException();

            if (!inspectOnly)
            {
                // Validate full ownership and metadata of the backup volume (Exigência 2)
                var backupVol = await d.Volumes.InspectAsync(backupVolumeName, ct);
                if (backupVol.Driver != "local") throw new InvalidOperationException("Backup volume driver must be local.");

                bool MatchBackupLabel(string key, string? expected) =>
                    expected != null && backupVol.Labels != null && backupVol.Labels.TryGetValue(key, out var v) && v == expected;

                if (!MatchBackupLabel("dunckops.remote-pg-backup", "1") ||
                    !MatchBackupLabel("pitr.company-id", s.CompanyId.ToString("D")) ||
                    !MatchBackupLabel("pitr.project-id", s.ProjectId.ToString("D")) ||
                    !MatchBackupLabel("dunckops.server-id", s.ServerId.ToString("D")) ||
                    !MatchBackupLabel("dunckops.binding-id", s.BindingId.ToString("D")) ||
                    !MatchBackupLabel("dunckops.agent-instance-id", s.AgentInstanceId.ToString("D")) ||
                    !MatchBackupLabel("pitr.provision-operation", s.OperationId.ToString("D")) ||
                    !MatchBackupLabel("dunckops.backup-id", r.BackupId.ToString("D")) ||
                    !MatchBackupLabel("dunckops.postgres-image", s.Image) ||
                    !MatchBackupLabel("dunckops.postgres-major", s.Major))
                {
                    throw new InvalidOperationException("Backup volume ownership or metadata mismatch.");
                }

                // Fencing: neither target volume nor container may exist
                var existingVolumes = await d.Volumes.ListAsync(new(), ct);
                var existingContainers = await d.Containers.ListContainersAsync(new() { All = true }, ct);
                if (existingVolumes.Volumes?.Any(x => x.Name == volumeName) == true ||
                    existingContainers.Any(x => x.Names.Contains("/" + name) || x.Names.Contains("/" + helperName)))
                    throw new InvalidOperationException("Destination container or volume already exists.");

                // Create target volume
                await d.Volumes.CreateAsync(new() { Name = volumeName, Driver = "local", Labels = labels }, ct);

                // Run helper container to verify backup and copy data
                var helper = await d.Containers.CreateContainerAsync(new()
                {
                    Name = helperName,
                    Image = image.ID,
                    User = "0:0",
                    Labels = labels,
                    Entrypoint = ["/bin/sh", "-c", RestoreCopyScript],
                    Cmd = ["restore", r.ExpectedManifestSha256],
                    HostConfig = new()
                    {
                        NetworkMode = "none",
                        ReadonlyRootfs = false,
                        RestartPolicy = new() { Name = RestartPolicyKind.No },
                        LogConfig = new() { Type = "none" },
                        SecurityOpt = ["no-new-privileges:true"],
                        Mounts =
                        [
                            // Backup volume mounted STRICTLY READ-ONLY
                            new() { Type = "volume", Source = backupVolumeName, Target = "/backup", ReadOnly = true, VolumeOptions = new() { NoCopy = true } },
                            // Destination volume mounted READ-WRITE
                            new() { Type = "volume", Source = volumeName, Target = RestoreRoot, ReadOnly = false, VolumeOptions = new() { NoCopy = true } }
                        ],
                        Memory = 512L * 1024 * 1024,
                        NanoCPUs = 1_000_000_000,
                        PidsLimit = 64
                    }
                }, ct);

                await d.Containers.StartContainerAsync(helper.ID, new(), ct);
                var helperWait = await d.Containers.WaitContainerAsync(helper.ID, ct);
                if (helperWait.StatusCode != 0) throw new InvalidOperationException("Helper copy or verification failed.");

                // Helper container is PRESERVED, never automatically removed (Exigência 3)

                // Create restored Postgres container
                var restoredContainer = await d.Containers.CreateContainerAsync(new()
                {
                    Name = name,
                    Image = image.ID,
                    Labels = labels,
                    Env = ["POSTGRES_USER=postgres", "POSTGRES_INITDB_ARGS=--auth-host=scram-sha-256"],
                    Entrypoint = ["/bin/sh", "-c", RestoreBootstrap],
                    Cmd = [],
                    ExposedPorts = new Dictionary<string, EmptyStruct> { ["5432/tcp"] = default },
                    HostConfig = new()
                    {
                        NetworkMode = "bridge",
                        RestartPolicy = new() { Name = RestartPolicyKind.UnlessStopped },
                        SecurityOpt = ["no-new-privileges:true"],
                        LogConfig = new() { Type = "none" },
                        Mounts = [new() { Type = "volume", Source = volumeName, Target = RestoreRoot, VolumeOptions = new() { NoCopy = true } }],
                        PortBindings = new Dictionary<string, IList<PortBinding>> { ["5432/tcp"] = [new() { HostIP = "127.0.0.1", HostPort = "" }] }
                    }
                }, ct);

                await d.Containers.StartContainerAsync(restoredContainer.ID, new(), ct);

                // Wait for Postgres in restored container to become ready with source password
                var ready = false;
                var readyDeadline = DateTime.UtcNow.AddSeconds(45);
                var sourceReqForInit = new RemotePostgresRequest(s.CompanyId, s.ProjectId, s.ServerId, s.BindingId, s.AgentInstanceId, s.OperationId, "postgres", s.Image!, s.Major!, s.Password!);

                while (DateTime.UtcNow < readyDeadline)
                {
                    var test = await RunRemotePostgresSqlAsync(d, restoredContainer.ID, sourceReqForInit, "SELECT 1;", ct);
                    if (test?.Trim() == "1") { ready = true; break; }
                    await Task.Delay(500, ct);
                }
                if (!ready) throw new InvalidOperationException("Restored container did not become ready.");

                // Execute password update to isolate restored credentials (Exigência 4)
                var alterPwdSql = $"ALTER USER postgres WITH PASSWORD '{r.NewTargetPassword}';";
                var alterRes = await RunRemotePostgresWriteSqlAsync(d, restoredContainer.ID, sourceReqForInit, alterPwdSql, ct);
                if (alterRes is null) throw new InvalidOperationException("Failed to isolate restored password.");

                // If target name differs from source name, rename database to target name
                if (r.TargetName != s.Name)
                {
                    var newReqPostgresDb = new RemotePostgresRequest(s.CompanyId, s.ProjectId, s.ServerId, s.BindingId, s.AgentInstanceId, s.OperationId, "postgres", s.Image!, s.Major!, r.NewTargetPassword!);
                    var renameSql = $"DO $$ BEGIN IF EXISTS (SELECT 1 FROM pg_database WHERE datname = '{s.Name}') AND NOT EXISTS (SELECT 1 FROM pg_database WHERE datname = '{r.TargetName}') THEN ALTER DATABASE \"{s.Name}\" RENAME TO \"{r.TargetName}\"; END IF; END $$;";
                    var renameRes = await RunRemotePostgresWriteSqlAsync(d, restoredContainer.ID, newReqPostgresDb, renameSql, ct);
                    if (renameRes is null) throw new InvalidOperationException("Failed to rename target database.");
                }

                // Verify real fixture data in restored target database using the new isolated password (Exigência 1)
                var targetReq = new RemotePostgresRequest(s.CompanyId, s.ProjectId, s.ServerId, s.BindingId, s.AgentInstanceId, s.OperationId, r.TargetName!, s.Image!, s.Major!, r.NewTargetPassword!);
                var fixtureCheckSql = "SELECT count(*)::text || ':' || md5(string_agg(id::text || ':' || payload, ',' ORDER BY id)) FROM dunckops_fixture;";
                var fixtureOutput = await RunRemotePostgresSqlAsync(d, restoredContainer.ID, targetReq, fixtureCheckSql, ct);
                var parts = fixtureOutput?.Split(':');
                if (parts is not { Length: 2 } || !int.TryParse(parts[0], out var actualCount) || !Regex.IsMatch(parts[1], @"\A[0-9a-f]{32}\z"))
                    throw new InvalidOperationException("Fixture verification query failed in restored target.");

                var actualMd5 = parts[1];
                var countMatch = actualCount == r.ExpectedFixtureCount.Value;
                var md5Match = string.Equals(actualMd5, r.ExpectedFixtureChecksumMd5, StringComparison.OrdinalIgnoreCase);

                if (!countMatch || !md5Match)
                    throw new InvalidOperationException($"Fixture data mismatch in restored target. Restored: count={actualCount}, md5={actualMd5}; Expected: count={r.ExpectedFixtureCount}, md5={r.ExpectedFixtureChecksumMd5}");
            }

            if (inspectOnly)
            {
                var allContainers = await d.Containers.ListContainersAsync(new() { All = true }, ct);
                var runtimeItem = allContainers.FirstOrDefault(x => x.Names.Contains("/" + name));
                var helperItem = allContainers.FirstOrDefault(x => x.Names.Contains("/" + helperName));
                if (runtimeItem == null)
                {
                    if (helperItem != null && helperItem.State == "running")
                    {
                        return Results.Ok(new
                        {
                            r.RestoreId,
                            provisionId = s.OperationId,
                            r.BackupId,
                            r.TargetName,
                            state = "reconciliation_required"
                        });
                    }

                    return Results.Ok(new
                    {
                        r.RestoreId,
                        provisionId = s.OperationId,
                        r.BackupId,
                        r.TargetName,
                        // Absence is not a durable proof that dispatch did not occur. Keep reservation.
                        state = "reconciliation_required"
                    });
                }
            }

            var runtime = await d.Containers.InspectContainerAsync(name, ct);
            var volume = await d.Volumes.InspectAsync(volumeName, ct);

            if (runtime.Name != "/" + name || runtime.Image != image.ID || runtime.State.Paused || runtime.State.Restarting ||
                runtime.HostConfig.Privileged || runtime.HostConfig.NetworkMode != "bridge" ||
                labels.Any(x => !runtime.Config.Labels.TryGetValue(x.Key, out var v) || v != x.Value) ||
                volume.Driver != "local" || labels.Any(x => volume.Labels is null || !volume.Labels.TryGetValue(x.Key, out var v) || v != x.Value) ||
                runtime.Mounts.Count(x => x.Type == "volume") != 1 ||
                !runtime.Mounts.Any(x => x.Type == "volume" && x.Name == volumeName && x.Destination == RestoreRoot && x.RW))
                throw new InvalidOperationException();

            if (runtime.NetworkSettings.Ports.Count != 1 ||
                !runtime.NetworkSettings.Ports.TryGetValue("5432/tcp", out var portBindings) || portBindings.Count != 1 ||
                portBindings[0].HostIP != "127.0.0.1" || !int.TryParse(portBindings[0].HostPort, out var targetPort) || targetPort is < 1 or > 65535)
                throw new InvalidOperationException();

            var proof = await ReadRestoreFileProofAsync(d, runtime.ID, ct) ?? throw new InvalidOperationException("Could not read restore proof.");

            // Bind restored manifest to expected manifest from selected backup (Exigência 2)
            if (!string.IsNullOrEmpty(r.ExpectedManifestSha256) && !string.Equals(proof.VerifiedManifestSha256, r.ExpectedManifestSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Verified manifest sha256 does not match expected backup manifest.");

            if (!runtime.State.Running)
            {
                var finalState = runtime.State.ExitCode == 0 ? "completed" : "failed";
                return Results.Ok(new
                {
                    r.RestoreId,
                    provisionId = s.OperationId,
                    r.BackupId,
                    r.TargetName,
                    state = finalState,
                    targetContainerId = runtime.ID,
                    targetPort,
                    targetVolumeName = volumeName,
                    proof.VerifiedManifestSha256,
                    proof.RestoredBytes,
                    proof.RestoredFileCount
                });
            }

            // In inspection/reconciliation mode, verify PostgreSQL is responding and query real fixture data (Exigência 1)
            var inspectTargetReq = new RemotePostgresRequest(s.CompanyId, s.ProjectId, s.ServerId, s.BindingId, s.AgentInstanceId, s.OperationId, r.TargetName!, s.Image!, s.Major!, r.NewTargetPassword!);
            var ping = await RunRemotePostgresSqlAsync(d, runtime.ID, inspectTargetReq, "SELECT 1;", ct);
            if (ping?.Trim() != "1")
            {
                // Partial initialization: container is running but database is not yet ready or credentials not yet applied
                // Never declare completed after partial initialization (Exigência 1)
                return Results.Ok(new
                {
                    r.RestoreId,
                    provisionId = s.OperationId,
                    r.BackupId,
                    r.TargetName,
                    state = "running",
                    targetContainerId = runtime.ID,
                    targetPort,
                    targetVolumeName = volumeName
                });
            }

            var fixtureQuerySql = "SELECT count(*)::text || ':' || md5(string_agg(id::text || ':' || payload, ',' ORDER BY id)) FROM dunckops_fixture;";
            var currentFixtureOutput = await RunRemotePostgresSqlAsync(d, runtime.ID, inspectTargetReq, fixtureQuerySql, ct);
            var fixtureParts = currentFixtureOutput?.Split(':');
            if (fixtureParts is not { Length: 2 } || !int.TryParse(fixtureParts[0], out var restoredRowCount) || !Regex.IsMatch(fixtureParts[1], @"\A[0-9a-f]{32}\z"))
            {
                // Fixture table not found or incomplete -> partial initialization or database mismatch
                return Results.Ok(new
                {
                    r.RestoreId,
                    provisionId = s.OperationId,
                    r.BackupId,
                    r.TargetName,
                    state = "running",
                    targetContainerId = runtime.ID,
                    targetPort,
                    targetVolumeName = volumeName
                });
            }

            var restoredChecksumMd5 = fixtureParts[1];
            var countMatches = restoredRowCount == r.ExpectedFixtureCount.Value;
            var md5Matches = string.Equals(restoredChecksumMd5, r.ExpectedFixtureChecksumMd5, StringComparison.OrdinalIgnoreCase);
            var manifestMatches = string.Equals(proof.VerifiedManifestSha256, r.ExpectedManifestSha256, StringComparison.OrdinalIgnoreCase);
            var isComparisonMatch = countMatches && md5Matches && manifestMatches;

            // Build verifiable comparison proof from real extracted query data
            var comparisonProof = JsonSerializer.Serialize(new
            {
                targetDatabase = r.TargetName,
                expectedRowCount = r.ExpectedFixtureCount,
                restoredRowCount,
                expectedChecksumMd5 = r.ExpectedFixtureChecksumMd5,
                restoredChecksumMd5,
                verifiedManifestSha256 = proof.VerifiedManifestSha256,
                expectedManifestSha256 = r.ExpectedManifestSha256,
                match = isComparisonMatch,
                verifiedAtUtc = DateTime.UtcNow.ToString("O")
            });

            var state = isComparisonMatch ? "completed" : "failed";

            return Results.Ok(new
            {
                r.RestoreId,
                provisionId = s.OperationId,
                r.BackupId,
                r.TargetName,
                state,
                targetContainerId = runtime.ID,
                targetPort,
                targetVolumeName = volumeName,
                proof.VerifiedManifestSha256,
                proof.RestoredBytes,
                proof.RestoredFileCount,
                comparisonProof
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Results.Json(new { code = "remote_postgres.restore_reconciliation_required", error = ex.GetType().Name }, statusCode: 409);
        }
        finally
        {
            RemotePostgresRestoreGate.Release();
        }
    }

    private static async Task<RestoreFileProof?> ReadRestoreFileProofAsync(IDockerClient d, string id, CancellationToken ct)
    {
        try
        {
            var archive = await d.Containers.GetArchiveFromContainerAsync(id, new() { Path = RestoreRoot + "/restore-proof" }, false, ct);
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
            if (entry is null || entry.Name != "restore-proof" || entry.Length is <= 0 or > 1024 ||
                entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) || entry.DataStream is null) return null;
            var proof = await JsonSerializer.DeserializeAsync<RestoreFileProof>(entry.DataStream, new JsonSerializerOptions(JsonSerializerDefaults.Web), ct);
            return await reader.GetNextEntryAsync(false, ct) is null && proof is not null &&
                Regex.IsMatch(proof.VerifiedManifestSha256 ?? "", @"\A[0-9a-fA-F]{64}\z") && proof.RestoredBytes > 0 && proof.RestoredFileCount > 0 ? proof : null;
        }
        catch
        {
            return null;
        }
    }
}
