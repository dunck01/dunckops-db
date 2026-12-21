using Docker.DotNet;
using Docker.DotNet.Models;
using System.Formats.Tar;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

internal sealed class SystemUpdates(IDockerClient docker)
{
    private const string Name = "dunckops-release-updater";
    private const string Root = "/opt/dunckops";
    private const string OwnerLabel = "dunckops.platform-updater";
    private readonly SemaphoreSlim gate = new(1, 1);
    private const string KindLabel = "dunckops.update.kind";
    internal record Request(string TargetVersion);
    internal record RollbackRequest(string TargetVersion, bool RestoreControlDb);
    // Kind: "update" or "rollback" (older updater containers carry no kind label: update).
    internal record Status(string OperationId, string TargetVersion, string State, string Code, string Kind = "update");
    private record Release(string Version);

    public async Task<IResult> StartAsync(Request request, CancellationToken ct)
    {
        if (!Regex.IsMatch(request.TargetVersion ?? "", @"\A[0-9]+\.[0-9]+\.[0-9]+\z") ||
            !System.Version.TryParse(request.TargetVersion, out var target))
            return Results.BadRequest(new { code = "invalid_target_version" });
        await gate.WaitAsync(ct);
        try
        {
            var previous = await FindAsync(ct);
            if (previous != null && (previous.State.Running || previous.State.Status == "created"))
                return Results.Conflict(new { code = "update_already_running" });
            // Reject redirects: approval must come from this exact official HTTPS origin.
            using var handler = new HttpClientHandler { AllowAutoRedirect = false };
            using var official = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
            using var response = await official.GetAsync("https://get.dunckops.com/version.json", ct);
            if (response.StatusCode != HttpStatusCode.OK)
                return Results.Json(new { code = "release_verification_unavailable" }, statusCode: 503);
            var release = await response.Content.ReadFromJsonAsync<Release>(cancellationToken: ct);
            if (release?.Version != request.TargetVersion)
                return Results.Conflict(new { code = "target_not_latest_approved_release" });

            var platform = await InspectPlatformAsync(ct);
            if (platform is null) return Results.Conflict(new { code = "unsupported_installation_metadata" });
            if (target <= platform.Value.Newest) return Results.Conflict(new { code = "target_must_be_newer" });
            return await LaunchAsync(previous, platform.Value.Agent, request.TargetVersion!, "update", ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Console.Error.WriteLine($"[SystemUpdates] Update start failed: {ex}");
            return Results.Json(new { code = "update_start_failed" }, statusCode: 503);
        }
        finally { gate.Release(); }
    }

    // The release to roll back to: the newest DunckOps API image kept on this server that is older than the running
    // one (update.sh keeps the previous release's images). Its pre-update backup is checked by rollback.sh itself.
    public async Task<string?> GetRollbackTargetAsync(CancellationToken ct)
    {
        var platform = await InspectPlatformAsync(ct);
        if (platform is null) return null;
        var images = await docker.Images.ListImagesAsync(new ImagesListParameters { All = false }, ct);
        System.Version? best = null;
        foreach (var tag in images.SelectMany(image => image.RepoTags ?? []))
        {
            var match = Regex.Match(tag, @"\Aghcr\.io/[A-Za-z0-9_.-]+/dunckops-api:([0-9]+\.[0-9]+\.[0-9]+)\z");
            if (match.Success && System.Version.TryParse(match.Groups[1].Value, out var version) &&
                version < platform.Value.Oldest && (best is null || version > best))
                best = version;
        }
        return best?.ToString(3);
    }

    public async Task<IResult> StartRollbackAsync(RollbackRequest request, CancellationToken ct)
    {
        if (!Regex.IsMatch(request.TargetVersion ?? "", @"\A[0-9]+\.[0-9]+\.[0-9]+\z") ||
            !System.Version.TryParse(request.TargetVersion, out var target))
            return Results.BadRequest(new { code = "invalid_target_version" });
        await gate.WaitAsync(ct);
        try
        {
            var previous = await FindAsync(ct);
            if (previous != null && (previous.State.Running || previous.State.Status == "created"))
                return Results.Conflict(new { code = "update_already_running" });
            var platform = await InspectPlatformAsync(ct);
            if (platform is null) return Results.Conflict(new { code = "unsupported_installation_metadata" });
            if (target >= platform.Value.Oldest) return Results.Conflict(new { code = "target_must_be_older" });
            return await LaunchAsync(previous, platform.Value.Agent, request.TargetVersion!,
                request.RestoreControlDb ? "rollback-restore-control-db" : "rollback", ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Console.Error.WriteLine($"[SystemUpdates] Rollback start failed: {ex}");
            return Results.Json(new { code = "update_start_failed" }, statusCode: 503);
        }
        finally { gate.Release(); }
    }

    // The four platform containers must belong to the standard installation; returns their oldest and newest release
    // (equal unless an update stopped halfway) and the agent container, whose image runs the updater.
    private async Task<(System.Version Oldest, System.Version Newest, ContainerInspectResponse Agent)?> InspectPlatformAsync(CancellationToken ct)
    {
        ContainerInspectResponse? agent = null;
        System.Version? oldest = null, newest = null;
        foreach (var name in new[] { "dunckops-api", "dunckops-worker", "dunckops-web", "dunckops-docker-agent" })
        {
            ContainerInspectResponse container;
            try { container = await docker.Containers.InspectContainerAsync(name, ct); }
            catch (DockerContainerNotFoundException) { return null; }
            var labels = new Dictionary<string, string>(container.Config.Labels);
            if (!container.State.Running || labels.GetValueOrDefault("dunckops.managed") != "true" ||
                labels.GetValueOrDefault("com.docker.compose.project") != "dunckops-platform" ||
                labels.GetValueOrDefault("com.docker.compose.project.working_dir") != Root ||
                labels.GetValueOrDefault("com.docker.compose.project.config_files") !=
                    $"{Root}/docker-compose.prod.yml,{Root}/docker-compose.docker-ops.prod.yml")
                return null;
            var image = await docker.Images.InspectImageAsync(container.Image, ct);
            if (!System.Version.TryParse(new Dictionary<string, string>(image.Config.Labels).GetValueOrDefault("org.opencontainers.image.version"), out var current))
                return null;
            if (oldest is null || current < oldest) oldest = current;
            if (newest is null || current > newest) newest = current;
            if (name == "dunckops-docker-agent") agent = container;
        }
        return (oldest!, newest!, agent!);
    }

    private async Task<IResult> LaunchAsync(ContainerInspectResponse? previous, ContainerInspectResponse agent,
        string targetVersion, string mode, CancellationToken ct)
    {
        if (previous != null)
            await docker.Containers.RemoveContainerAsync(previous.ID, new ContainerRemoveParameters(), ct);
        var id = Guid.NewGuid().ToString("N");
        var kind = mode == "update" ? "update" : "rollback";
        var version = await docker.System.GetVersionAsync(ct);
        var created = await docker.Containers.CreateContainerAsync(new CreateContainerParameters
        {
            Name = Name,
            Image = agent.Image,
            Entrypoint = new[] { "/bin/bash", "/app/update-runner.sh" },
            Cmd = new[] { targetVersion, id, mode },
            Env = new[] { $"DOCKER_API_VERSION={version.APIVersion}" },
            Labels = new Dictionary<string, string>
            {
                [OwnerLabel] = "true", ["dunckops.update.operation"] = id,
                ["dunckops.update.target"] = targetVersion, [KindLabel] = kind
            },
            HostConfig = new HostConfig
            {
                AutoRemove = false,
                NetworkMode = "host",
                Mounts = new List<Mount>
                {
                    new() { Type = "bind", Source = "/var/run/docker.sock", Target = "/var/run/docker.sock" },
                    new() { Type = "bind", Source = Root, Target = Root }
                },
                LogConfig = new LogConfig { Type = "local", Config = new Dictionary<string, string> { ["max-size"] = "1m", ["max-file"] = "2" } }
            }
        }, ct);
        try
        {
            if (!await docker.Containers.StartContainerAsync(created.ID, new ContainerStartParameters(), ct))
                throw new InvalidOperationException("Updater did not start.");
        }
        catch
        {
            await docker.Containers.RemoveContainerAsync(created.ID, new ContainerRemoveParameters(), CancellationToken.None);
            throw;
        }
        return Results.Accepted(value: new Status(id, targetVersion, "queued", "accepted", kind));
    }

    private async Task<ContainerInspectResponse?> FindAsync(CancellationToken ct)
    {
        try
        {
            var container = await docker.Containers.InspectContainerAsync(Name, ct);
            if (!container.Config.Labels.TryGetValue(OwnerLabel, out var owner) || owner != "true")
                throw new InvalidOperationException("Updater container name is not owned.");
            return container;
        }
        catch (DockerApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { return null; }
    }

    public async Task<Status?> GetAsync(CancellationToken ct)
    {
        var container = await FindAsync(ct);
        if (container == null) return null;
        var labels = container.Config.Labels;
        var kind = labels.TryGetValue(KindLabel, out var labelKind) && labelKind == "rollback" ? "rollback" : "update";
        var fallback = new Status(labels["dunckops.update.operation"], labels["dunckops.update.target"],
            container.State.Running || container.State.Status == "created" ? "queued" : "completion_unknown", "status_unavailable", kind);
        try
        {
            var archive = await docker.Containers.GetArchiveFromContainerAsync(container.ID,
                new GetArchiveFromContainerParameters { Path = "/update-status.json" }, false, ct);
            using var stream = archive.Stream;
            using var buffer = new MemoryStream();
            var chunk = new byte[4096];
            int count;
            // Docker's archive stream is non-seekable; bound it before parsing TAR.
            while ((count = await stream.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + count > 32768) return fallback;
                buffer.Write(chunk, 0, count);
            }
            buffer.Position = 0;
            using var reader = new TarReader(buffer);
            var entry = await reader.GetNextEntryAsync(cancellationToken: ct);
            if (entry?.DataStream == null || entry.Name != "update-status.json" || entry.Length > 4096 ||
                entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)) return fallback;
            var status = await JsonSerializer.DeserializeAsync<Status>(entry.DataStream,
                new JsonSerializerOptions(JsonSerializerDefaults.Web), ct);
            if (status == null || status.OperationId != fallback.OperationId || status.TargetVersion != fallback.TargetVersion)
                return fallback;
            status = status with { Kind = kind };
            var code = status.State switch
            {
                "queued" => "accepted", "backup" => "backup_running", "pulling" => "pulling_images",
                "restarting" => "restarting_platform", "completed" => "release_verified",
                "failed" => "update_failed_manual_recovery",
                "blocked" => "rollback_needs_control_db_restore", "aborted" => "rollback_not_changed", _ => null
            };
            if (code == null || status.Code != code) return fallback;
            if (!container.State.Running && status.State is not ("completed" or "failed" or "blocked" or "aborted"))
                return fallback with { State = "completion_unknown", Code = "updater_interrupted_manual_recovery" };
            return status;
        }
        catch (DockerApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { return fallback; }
        catch (JsonException) { return fallback; }
        catch (IOException) { return fallback; }
    }
}
