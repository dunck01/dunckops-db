using Docker.DotNet;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

internal sealed class EngineRegistration(IDockerClient docker, IConfiguration cfg)
{
    private bool Authorized(HttpRequest request)
    {
        var expected = cfg["AGENT_KEY"];
        if (string.IsNullOrWhiteSpace(expected) || !request.Headers.TryGetValue("X-Agent-Key", out var provided) || provided.Count != 1) return false;
        var actual = provided.ToString();
        return actual.Length <= 4096 && CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(expected)), SHA256.HashData(Encoding.UTF8.GetBytes(actual)));
    }

    public async Task<IResult> GetHostAsync(HttpRequest request, CancellationToken ct)
    {
        if (!Authorized(request)) return Results.Unauthorized();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var info = await docker.System.GetSystemInfoAsync(deadline.Token);
            if (string.IsNullOrWhiteSpace(info.ID) || info.ID.Length > 256 || info.ID.Any(char.IsControl)) return Results.StatusCode(503);
            return Results.Ok(new { agentId = info.ID, name = info.Name is { Length: > 0 and <= 256 } ? info.Name : "docker-host" });
        }
        catch (Exception ex) when (ex is DockerApiException or HttpRequestException or OperationCanceledException) { return Results.StatusCode(503); }
    }

    public async Task<IResult> GetContainerPresenceAsync(HttpRequest request, Guid companyId, string containerId, CancellationToken ct)
    {
        if (!Authorized(request)) return Results.Unauthorized();
        if (companyId == Guid.Empty || !Regex.IsMatch(containerId, "\\A[a-f0-9]{64}\\z", RegexOptions.CultureInvariant))
            return Results.BadRequest(new { code = "engine_registration.invalid_request" });
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var host = await docker.System.GetSystemInfoAsync(deadline.Token);
            if (string.IsNullOrWhiteSpace(host.ID) || host.ID.Length > 256 || host.ID.Any(char.IsControl)) return Results.StatusCode(503);
            var present = true;
            try
            {
                var container = await docker.Containers.InspectContainerAsync(containerId, deadline.Token);
                if (container.ID != containerId) return Results.StatusCode(503);
            }
            catch (DockerContainerNotFoundException) { present = false; }
            // An unavailable or replaced daemon must never attest absence on the registered host.
            if (!present && (await docker.System.GetSystemInfoAsync(deadline.Token)).ID != host.ID) return Results.StatusCode(503);
            return Results.Ok(new { agentId = host.ID, companyId, containerId, present });
        }
        catch (Exception ex) when (ex is DockerApiException or HttpRequestException or OperationCanceledException)
        { return Results.StatusCode(503); }
    }

    public async Task<IResult> InspectAsync(HttpRequest request, Guid companyId, string containerId, string engine, string scope, string? databaseName, CancellationToken ct,
        string purpose = "source")
    {
        if (!Authorized(request)) return Results.Unauthorized();
        databaseName ??= "";
        var restoreTarget = purpose == "restore-target";
        if (purpose is not ("source" or "restore-target") || restoreTarget && engine is not ("mysql" or "mariadb") ||
            companyId == Guid.Empty || engine is not ("mysql" or "mariadb" or "mongodb" or "cassandra") ||
            !Regex.IsMatch(containerId, "\\A[a-zA-Z0-9][a-zA-Z0-9_.-]{0,255}\\z", RegexOptions.CultureInvariant) ||
            scope != "instance" || databaseName != "") return Results.BadRequest(new { code = "engine_registration.invalid_request" });
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var configuration = cfg;
            var info = await docker.System.GetSystemInfoAsync(deadline.Token);
            var source = await docker.Containers.InspectContainerAsync(containerId, deadline.Token);
            var labels = source.Config?.Labels;
            var bootstrapTmpfs = engine is "mysql" or "mariadb" or "mongodb" or "cassandra" && source.HostConfig?.Tmpfs is { Count: 1 } tmpfs &&
                tmpfs.TryGetValue("/run/engine-provisioning", out var tmpfsOptions) &&
                tmpfsOptions == "rw,noexec,nosuid,size=1m,mode=0700";
            var mysqlTargetCommand = engine == "mysql"
                ? new[] { "--no-defaults", "--datadir=/var/lib/mysql", "--socket=/tmp/mysql.sock", "--pid-file=/tmp/mysql.pid",
                    "--bind-address=127.0.0.1", "--skip-log-bin", "--event-scheduler=OFF", "--read-only=ON", "--skip-name-resolve",
                    "--skip-replica-start", "--super-read-only=ON", "--persisted-globals-load=OFF", "--mysqlx=OFF" }
                : new[] { "--no-defaults", "--datadir=/var/lib/mysql", "--socket=/tmp/mysql.sock", "--pid-file=/tmp/mysql.pid",
                    "--bind-address=127.0.0.1", "--skip-log-bin", "--event-scheduler=OFF", "--read-only=ON", "--skip-name-resolve", "--skip-slave-start" };
            var mysqlRestoreCommand = restoreTarget && engine is "mysql" or "mariadb" && labels != null &&
                labels.TryGetValue("pitr.mysql-operations", out var commandRole) && commandRole == "target" &&
                source.Config?.Entrypoint is { Count: 1 } entrypoint && entrypoint[0] == (engine == "mysql" ? "mysqld" : "mariadbd") &&
                source.Config.Cmd?.SequenceEqual(mysqlTargetCommand, StringComparer.Ordinal) == true;
            var mysqlRestoreTmpfs = restoreTarget && engine is "mysql" or "mariadb" &&
                labels != null && labels.TryGetValue("pitr.mysql-operations", out var restoreRole) && restoreRole == "target" &&
                source.HostConfig?.Tmpfs is { Count: 2 } targetTmpfs &&
                targetTmpfs.TryGetValue("/tmp", out var tmpOptions) && tmpOptions == "rw,noexec,nosuid,size=256m,mode=1777" &&
                targetTmpfs.TryGetValue("/run/mysqld", out var runOptions) && runOptions == "rw,noexec,nosuid,size=16m,mode=1777" &&
                source.HostConfig.ReadonlyRootfs && source.HostConfig.CapDrop?.Contains("ALL", StringComparer.Ordinal) == true &&
                source.HostConfig.SecurityOpt?.Contains("no-new-privileges:true", StringComparer.Ordinal) == true;
            // A managed source of this company that is only stopped is a transient state (restart, maintenance): report it
            // distinctly so protection waits for the source instead of failing for good. Every other check still applies.
            if (labels != null && labels.TryGetValue("pitr.managed", out var stoppedManaged) && stoppedManaged == "true" &&
                labels.TryGetValue("pitr.company-id", out var stoppedOwner) && stoppedOwner == companyId.ToString("D") &&
                labels.TryGetValue("pitr.engine", out var stoppedEngine) && stoppedEngine == engine &&
                (source.State?.Running != true || source.State.Paused || source.State.Restarting))
                return Results.Json(new { code = "engine_registration.source_not_running" }, statusCode: 409);
            if (labels == null || !labels.TryGetValue("pitr.managed", out var managed) || managed != "true" ||
                !labels.TryGetValue("pitr.company-id", out var owner) || owner != companyId.ToString("D") ||
                !labels.TryGetValue("pitr.engine", out var declaredEngine) || declaredEngine != engine ||
                !Regex.IsMatch(source.ID ?? "", "\\A[a-f0-9]{64}\\z", RegexOptions.CultureInvariant) ||
                Regex.IsMatch(containerId, "\\A[a-f0-9]{64}\\z", RegexOptions.CultureInvariant) && source.ID != containerId ||
                source.State?.Running != true || source.State.Paused || source.State.Restarting ||
                source.HostConfig == null || source.HostConfig.Privileged || source.HostConfig.Tmpfs?.Count > 0 && !bootstrapTmpfs && !mysqlRestoreTmpfs ||
                source.HostConfig.Devices?.Count > 0 || source.HostConfig.DeviceRequests?.Count > 0 ||
                source.HostConfig.NetworkMode?.StartsWith("container:", StringComparison.Ordinal) == true ||
                labels.Keys.Any(k => k.StartsWith("com.docker.swarm.", StringComparison.Ordinal) || k.StartsWith("io.kubernetes.", StringComparison.Ordinal)))
                return Results.Json(new { code = "engine_registration.source_ineligible" }, statusCode: 403);
            if (restoreTarget && engine is "mysql" or "mariadb" &&
                (!labels.TryGetValue("pitr.mysql-operations", out var mysqlRole) || mysqlRole != "target" ||
                 source.HostConfig.NetworkMode != "none" || source.HostConfig.PortBindings?.Count > 0 || source.HostConfig.PublishAllPorts))
                return Results.Json(new { code = "engine_registration.restore_target_ineligible" }, statusCode: 403);
            var paths = engine switch
            {
                "mysql" or "mariadb" => new[] { "/var/lib/mysql" },
                "mongodb" => new[] { "/data/db", "/data/configdb" },
                _ => new[] { "/var/lib/cassandra" }
            };
            var required = paths[0];
            if (source.Mounts == null || source.Mounts.Count(m => m.Destination == required) != 1 ||
                source.Mounts.Any(m => !paths.Contains(m.Destination, StringComparer.Ordinal)) ||
                source.Mounts.Select(m => m.Name).Distinct(StringComparer.Ordinal).Count() != source.Mounts.Count)
                return Results.Json(new { code = "engine_registration.datadir_ineligible" }, statusCode: 403);
            foreach (var mount in source.Mounts)
            {
                if (mount.Type != "volume" || !mount.RW || !Regex.IsMatch(mount.Name ?? "", "\\A[a-zA-Z0-9][a-zA-Z0-9_.-]{0,254}\\z") ||
                    mount.Name == (configuration["DUNCKOPS_LOCAL_BACKUP_VOLUME"] ?? "dunckops-local-backups"))
                    return Results.Json(new { code = "engine_registration.datadir_ineligible" }, statusCode: 403);
                var volume = await docker.Volumes.InspectAsync(mount.Name, deadline.Token);
                if (volume.Driver != "local" || volume.Options?.Count > 0 || volume.Mountpoint != mount.Source)
                    return Results.Json(new { code = "engine_registration.datadir_ineligible" }, statusCode: 403);
                var ownedRestoreVolume = volume.Labels != null && volume.Labels.TryGetValue("pitr.mysql-operations", out var mysqlVolumeRole) && mysqlVolumeRole == "target" &&
                    volume.Labels.TryGetValue("pitr.company-id", out var mysqlTenant) && mysqlTenant == companyId.ToString("D");
                if (restoreTarget && !ownedRestoreVolume)
                    return Results.Json(new { code = "engine_registration.restore_target_ineligible" }, statusCode: 403);
                var declarations = source.HostConfig.Mounts?.Where(m => m.Target == mount.Destination).ToArray() ?? [];
                var binds = source.HostConfig.Binds?.Select(b => b.Split(':')).Where(b => b.Length >= 2 && b[1] == mount.Destination).ToArray() ?? [];
                if (engine == "mongodb" && mount.Destination == "/data/configdb" && declarations.Length + binds.Length == 0) continue;
                if (declarations.Length + binds.Length != 1 || declarations.Length == 1 &&
                    (declarations[0].Type != "volume" || declarations[0].Source != mount.Name || declarations[0].ReadOnly ||
                        restoreTarget && declarations[0].VolumeOptions?.DriverConfig != null) ||
                    binds.Length == 1 && (binds[0].Length is not (2 or 3) || binds[0][0] != mount.Name ||
                        binds[0].Length == 3 && binds[0][2] != "rw"))
                    return Results.Json(new { code = "engine_registration.datadir_ineligible" }, statusCode: 403);
            }
            if (restoreTarget)
            {
                var dataName = source.Mounts.Single(m => m.Destination == required).Name;
                var containers = await docker.Containers.ListContainersAsync(new Docker.DotNet.Models.ContainersListParameters { All = true }, deadline.Token);
                foreach (var other in containers.Where(c => c.ID != source.ID))
                {
                    var inspect = await docker.Containers.InspectContainerAsync(other.ID, deadline.Token);
                    if (inspect.Mounts.Any(m => m.Type == "volume" && m.Name == dataName))
                        return Results.Json(new { code = "engine_registration.restore_target_ineligible" }, statusCode: 403);
                }
            }
            if (engine is "mysql" or "mariadb" && source.Config?.Cmd?.Any(arg => arg.Contains("--datadir", StringComparison.OrdinalIgnoreCase) ||
                arg.Contains("--defaults", StringComparison.OrdinalIgnoreCase)) == true && !mysqlRestoreCommand)
                return Results.Json(new { code = "engine_registration.datadir_ineligible" }, statusCode: 403);
            if (string.IsNullOrWhiteSpace(info.ID) || info.ID.Length > 256 || info.ID.Any(char.IsControl)) return Results.StatusCode(503);
            return Results.Ok(new { agentId = info.ID, containerId = source.ID, engine, scope, databaseName });
        }
        catch (DockerApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { return Results.NotFound(new { code = "engine_registration.source_not_found" }); }
        catch (Exception ex) when (ex is DockerApiException or HttpRequestException or OperationCanceledException) { return Results.StatusCode(503); }
    }
}
