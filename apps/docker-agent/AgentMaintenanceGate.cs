using Docker.DotNet;
using Docker.DotNet.Models;
using System.Globalization;

// A persistent admission fence, not a request to stop native work. Control containers are NEVER started or deleted.
internal sealed class AgentMaintenanceGate(IDockerClient docker, IConfiguration configuration)
{
    private readonly SemaphoreSlim mutex = new(1, 1);
    private int active;
    internal sealed record Request(Guid OperationId, long Revision);
    private string? Binding => Guid.TryParse(configuration["AGENT_BINDING_ID"], out var id) && id != Guid.Empty ? id.ToString("N") : null;
    private string Instance => configuration["AGENT_INSTANCE_ID"] ?? "";
    private string Name(Guid id) => $"dunckops-maintenance-{Binding}-{id:N}";

    public async Task<bool> EnterAsync(HttpContext context)
    {
        if (Binding == null) return true; // Local legacy installation; cannot advertise the maintenance protocol.
        await mutex.WaitAsync(context.RequestAborted);
        try
        {
            var markers = await Markers(context.RequestAborted);
            var floor = Floor(markers);
            var frozen = markers.Any(x => x.Labels.MaintenanceLabel("dunckops.maintenance.kind") == "gate" &&
                !markers.Any(y => y.Labels.MaintenanceLabel("dunckops.maintenance.kind") == "release" &&
                    y.Labels.MaintenanceLabel("dunckops.maintenance.gate") == x.ID));
            if (frozen || !long.TryParse(context.Request.Headers["X-DunckOps-Binding-Revision"], out var requested) || requested != floor)
            {
                context.Response.StatusCode = 409;
                await context.Response.WriteAsJsonAsync(new { code = frozen ? "agent_maintenance.fenced" : "agent_maintenance.revision_stale" });
                return false;
            }
            active++; return true;
        }
        catch
        {
            context.Response.StatusCode = 503;
            await context.Response.WriteAsJsonAsync(new { code = "agent_maintenance.admission_unverified" });
            return false;
        }
        finally { mutex.Release(); }
    }
    public async Task ExitAsync()
    {
        if (Binding == null) return;
        await mutex.WaitAsync(); try { active--; } finally { mutex.Release(); }
    }

    public async Task<IResult> ExecuteAsync(string action, Request request, CancellationToken ct)
    {
        if (Binding == null || request.OperationId == Guid.Empty || request.Revision < 1 || action is not ("acquire" or "inspect" or "release" or "advance" or "inspect_epoch" or "initialize"))
            return Results.Json(new { code = "agent_maintenance.unsupported" }, statusCode: 409);
        await mutex.WaitAsync(ct);
        try
        {
            var markers = await Markers(ct);
            var floor = Floor(markers);
            if (action == "initialize")
            {
                var initialName = Name(request.OperationId) + "-initial";
                if (markers.Any(x => x.Names.Contains("/" + initialName) && x.Labels.MaintenanceLabel("dunckops.maintenance.revision") == request.Revision.ToString(CultureInfo.InvariantCulture)))
                    return Results.Ok(new { state = "advanced", protocolVersion = 1, revisionFloor = floor });
                // Initial association/reconciled activation only. Never overwrite an existing generation.
                if (markers.Count != 0 || active != 0 || await HasNativeWork(ct)) return Results.Conflict(new { code = "agent_maintenance.initialization_refused" });
                await CreateMarker(initialName, "epoch", request, null, ct);
                return Results.Ok(new { state = "advanced", protocolVersion = 1, revisionFloor = request.Revision });
            }
            if (action is "advance" or "inspect_epoch")
            {
                var epochName = Name(request.OperationId) + "-epoch";
                var epoch = markers.SingleOrDefault(x => x.Names.Contains("/" + epochName) && x.Labels.MaintenanceLabel("dunckops.maintenance.kind") == "epoch");
                if (epoch != null) return Results.Ok(new { state = epoch.Labels.MaintenanceLabel("dunckops.maintenance.revision") == request.Revision.ToString(CultureInfo.InvariantCulture) ? "advanced" : "unknown", protocolVersion = 1, revisionFloor = floor });
                if (action == "inspect_epoch") return Results.Ok(new { state = "unknown", protocolVersion = 1, revisionFloor = floor });
                if (request.Revision != floor + 2) return Results.Conflict(new { code = "agent_maintenance.revision_stale" });
                await CreateMarker(epochName, "epoch", request, null, ct);
                return Results.Ok(new { state = "advanced", protocolVersion = 1, revisionFloor = request.Revision });
            }
            var name = Name(request.OperationId);
            var gate = markers.SingleOrDefault(x => x.Names.Contains("/" + name));
            var released = gate == null ? null : markers.SingleOrDefault(x => x.Labels.MaintenanceLabel("dunckops.maintenance.gate") == gate.ID);
            if (action == "inspect") return Results.Ok(new { state = released != null ? "released" : gate?.Labels.MaintenanceLabel("dunckops.maintenance.kind") ?? "unknown", protocolVersion = 1, revisionFloor = floor });
            if (action == "acquire" && gate != null)
                return Results.Ok(new { state = released != null ? "released" : gate.Labels.MaintenanceLabel("dunckops.maintenance.kind"), protocolVersion = 1 });
            if (action == "release")
            {
                if (gate?.Labels.MaintenanceLabel("dunckops.maintenance.kind") != "gate" || request.Revision != long.Parse(gate.Labels["dunckops.maintenance.revision"], CultureInfo.InvariantCulture) + 2 ||
                    released != null && released.Labels.MaintenanceLabel("dunckops.maintenance.revision") != request.Revision.ToString(CultureInfo.InvariantCulture))
                    return Results.Conflict(new { code = "agent_maintenance.operation_mismatch" });
                if (released == null) await CreateMarker(name + "-released", "release", request, gate.ID, ct);
                return Results.Ok(new { state = "released", protocolVersion = 1 });
            }
            if (markers.Any(x => x.Labels.MaintenanceLabel("dunckops.maintenance.kind") == "gate" &&
                !markers.Any(y => y.Labels.MaintenanceLabel("dunckops.maintenance.gate") == x.ID)))
                return Results.Conflict(new { code = "agent_maintenance.other_operation" });
            var busy = request.Revision != floor || active != 0 || await HasNativeWork(ct);
            // Persist even a refusal. A delayed acquire of this same operation can never freeze the agent later.
            await CreateMarker(name, busy ? "refused" : "gate", request, null, ct);
            return Results.Ok(new { state = busy ? "refused" : "gate", protocolVersion = 1 });
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        { return Results.Json(new { code = "agent_maintenance.result_unknown" }, statusCode: 503); }
        finally { mutex.Release(); }
    }

    private async Task<IList<ContainerListResponse>> Markers(CancellationToken ct)
    {
        var rows = await docker.Containers.ListContainersAsync(new() { All = true, Filters = new Dictionary<string, IDictionary<string, bool>> {
            ["label"] = new Dictionary<string, bool> { [$"dunckops.maintenance.binding={Binding}"] = true } } }, ct);
        if (rows.Any(x => x.State is not ("created" or "exited") || x.Labels.MaintenanceLabel("dunckops.maintenance.instance") != Instance ||
            x.Labels.MaintenanceLabel("dunckops.maintenance.kind") is not ("gate" or "refused" or "release" or "epoch")))
            throw new InvalidOperationException("Maintenance evidence is inconsistent.");
        return rows;
    }
    private static long Floor(IEnumerable<ContainerListResponse> markers) => markers.Where(x => x.Labels.MaintenanceLabel("dunckops.maintenance.kind") is "release" or "epoch")
        .Select(x => long.TryParse(x.Labels.MaintenanceLabel("dunckops.maintenance.revision"), out var revision) ? revision : long.MaxValue).DefaultIfEmpty(1).Max();
    private async Task CreateMarker(string name, string kind, Request request, string? gate, CancellationToken ct)
    {
        var self = await docker.Containers.InspectContainerAsync("dunckops-remote-agent-" + Binding, ct);
        if (self.Config.Env.Count(x => x == "AGENT_INSTANCE_ID=" + Instance) != 1) throw new InvalidOperationException();
        if ((await docker.Images.InspectImageAsync(self.Image, ct)).Config.Volumes?.Count > 0) throw new InvalidOperationException();
        await docker.Containers.CreateContainerAsync(new() { Name = name, Image = self.Image, Entrypoint = ["/bin/false"], Cmd = [],
            Labels = new Dictionary<string, string> { ["dunckops.maintenance.binding"] = Binding!, ["dunckops.maintenance.instance"] = Instance,
                ["dunckops.maintenance.operation"] = request.OperationId.ToString("N"), ["dunckops.maintenance.kind"] = kind,
                ["dunckops.maintenance.revision"] = request.Revision.ToString(CultureInfo.InvariantCulture), ["dunckops.maintenance.gate"] = gate ?? "" },
            HostConfig = new() { NetworkMode = "none", ReadonlyRootfs = true, CapDrop = ["ALL"], RestartPolicy = new() { Name = RestartPolicyKind.No } } }, ct);
    }
    private async Task<bool> HasNativeWork(CancellationToken ct)
    {
        var running = await docker.Containers.ListContainersAsync(new() { All = true }, ct);
        foreach (var item in running)
        {
            if (item.Labels.ContainsKey("dunckops.remote-agent-binding")) continue;
            if (item.Labels.ContainsKey("dunckops.maintenance.binding") || item.Labels.MaintenanceLabel("dunckops.backup-dispatch-fence") == "1") continue;
            if (!item.Labels.Keys.Any(x => x.StartsWith("pitr.", StringComparison.Ordinal) || x.StartsWith("dunckops.", StringComparison.Ordinal))) continue;
            var c = await docker.Containers.InspectContainerAsync(item.ID, ct);
            if (!c.State.Running)
            {
                if (c.State.Status == "exited" && !c.State.Restarting && c.HostConfig.RestartPolicy.Name is RestartPolicyKind.No or RestartPolicyKind.Undefined &&
                    DateTime.TryParse(c.State.FinishedAt, out var finished) && DateTime.TryParse(c.State.StartedAt, out var started) && finished >= started && started.Year > 2000) continue;
                return true;
            }
            var engine = item.Labels.MaintenanceLabel("pitr.engine");
            var dataPath = engine switch { "postgresql" => "/var/lib/postgresql/data", "mysql" or "mariadb" => "/var/lib/mysql", "mongodb" => "/data/db", _ => null };
            if (dataPath == null || !c.Mounts.Any(x => x.Type == "volume" && x.Destination == dataPath)) return true;
            var top = await docker.Containers.ListProcessesAsync(item.ID, new() { PsArgs = "-eo comm" }, ct);
            var allowed = new[] { "postgres", "mysqld", "mariadbd", "mongod", "docker-init", "tini" };
            if (top.Processes.Count == 0 || top.Processes.Any(x => x.Count != 1 || !allowed.Contains(x[0], StringComparer.Ordinal))) return true;
        }
        return false;
    }
}

internal static class AgentMaintenanceLabels
{
    internal static string? MaintenanceLabel(this IDictionary<string, string> labels, string key) => labels.TryGetValue(key, out var value) ? value : null;
}
