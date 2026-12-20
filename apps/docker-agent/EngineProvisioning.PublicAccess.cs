using System.Net;
using Docker.DotNet;
using Docker.DotNet.Models;

// Internet access for one managed database: a small proxy container (the agent image in tcp-proxy mode) publishes a port
// on every interface and forwards to the database over its Docker network. The database itself keeps listening only on
// this server: nothing is recreated or restarted, and turning access off removes the proxy.
internal static partial class EngineProvisioning
{
    internal sealed record PublicAccessRequest(bool Enabled, int InternalPort, int? PublicPort, string? Allow);
    internal sealed record PublicAccessState(bool Enabled, int? PublicPort, string? Allow, bool Running);

    const string ProxyRoleLabel = "public-proxy";
    const string ProxyForLabel = "pitr.public-proxy-for";

    public static void MapPublicAccess(WebApplication app)
    {
        app.MapGet("/api/containers/{containerName}/public-access", async (string containerName, IDockerClient docker, CancellationToken ct) =>
        {
            var target = await InspectManagedTargetAsync(docker, containerName, ct);
            if (target is null) return Results.NotFound();
            var proxy = await FindProxyAsync(docker, target.ID, ct);
            return Results.Ok(proxy is null ? new PublicAccessState(false, null, null, false) : await DescribeAsync(docker, proxy.ID, ct));
        });

        app.MapPost("/api/containers/{containerName}/public-access", async (string containerName, PublicAccessRequest request, IDockerClient docker,
            IConfiguration configuration, CancellationToken ct) =>
        {
            if (request.InternalPort is < 1 or > 65535 || request.PublicPort is { } wanted && wanted is < 1024 or > 65535
                || !TcpProxy.TryParseAllowlist(request.Allow, out _))
                return Results.Json(new { code = "public_access.invalid_request" }, statusCode: 422);
            var target = await InspectManagedTargetAsync(docker, containerName, ct);
            if (target is null) return Results.NotFound();

            var previous = await FindProxyAsync(docker, target.ID, ct) is { } current ? await docker.Containers.InspectContainerAsync(current.ID, ct) : null;
            await RemoveProxiesAsync(docker, target.ID, ct);
            if (!request.Enabled) return Results.Ok(new PublicAccessState(false, null, null, false));

            var (network, targetHost) = ProxyRoute(target);
            if (network is null || targetHost is null) return Results.Json(new { code = "public_access.no_network" }, statusCode: 409);
            var image = await OwnImageAsync(docker, configuration, ct);
            var labels = new Dictionary<string, string>
            {
                ["pitr.managed"] = "true", ["pitr.role"] = ProxyRoleLabel, [ProxyForLabel] = target.ID
            };
            if (target.Config?.Labels?.TryGetValue("pitr.company-id", out var company) == true) labels["pitr.company-id"] = company;
            var name = $"{target.Name.TrimStart('/')}-public";
            if (name.Length > 63) name = $"dunckops-public-{target.ID[..12]}";

            var tried = new HashSet<int>();
            for (var attempt = 0; attempt < (request.PublicPort is null ? 10 : 1); attempt++)
            {
                var port = request.PublicPort ?? await ReserveAvailableHostPortAsync(docker, tried, ct);
                tried.Add(port);
                string? proxyId = null;
                try
                {
                    var created = await docker.Containers.CreateContainerAsync(new CreateContainerParameters
                    {
                        Name = name, Image = image, Labels = labels,
                        Entrypoint = ["dotnet", "DunckOps.DockerAgent.dll"], Cmd = ["tcp-proxy"],
                        Env = [$"PROXY_TARGET_HOST={targetHost}", $"PROXY_TARGET_PORT={request.InternalPort}", $"PROXY_ALLOW={request.Allow ?? ""}",
                            "DOTNET_gcServer=0", "DOTNET_GCHeapHardLimit=0x4000000", "DOTNET_EnableDiagnostics=0"],
                        ExposedPorts = new Dictionary<string, EmptyStruct> { [$"{TcpProxy.ListenPort}/tcp"] = default },
                        HostConfig = new HostConfig
                        {
                            NetworkMode = network,
                            RestartPolicy = new RestartPolicy { Name = RestartPolicyKind.UnlessStopped },
                            Memory = 128L * 1024 * 1024,
                            ReadonlyRootfs = true,
                            Tmpfs = new Dictionary<string, string> { ["/tmp"] = "rw,noexec,nosuid,size=8m" },
                            CapDrop = ["ALL"],
                            SecurityOpt = ["no-new-privileges"],
                            PortBindings = new Dictionary<string, IList<PortBinding>>
                            {
                                [$"{TcpProxy.ListenPort}/tcp"] = [new() { HostIP = "0.0.0.0", HostPort = port.ToString(System.Globalization.CultureInfo.InvariantCulture) }]
                            }
                        }
                    }, ct);
                    proxyId = created.ID;
                    await docker.Containers.StartContainerAsync(proxyId, new ContainerStartParameters(), ct);
                    return Results.Ok(await DescribeAsync(docker, proxyId, ct));
                }
                catch (DockerApiException ex) when (ex.Message.Contains("port is already allocated", StringComparison.OrdinalIgnoreCase)
                    || ex.Message.Contains("address already in use", StringComparison.OrdinalIgnoreCase))
                {
                    if (proxyId != null) await RemoveQuietlyAsync(docker, proxyId);
                    if (request.PublicPort is not null)
                    {
                        if (previous != null) await RecreateAsync(docker, previous, previous.Image, ct);
                        return Results.Json(new { code = "public_access.port_in_use", port }, statusCode: 409);
                    }
                }
                finally
                {
                    await ReleaseInFlightHostPortAsync(request.PublicPort is null ? port : 0);
                }
            }
            // A change that could not be applied leaves the previous access as it was.
            if (previous != null) await RecreateAsync(docker, previous, previous.Image, ct);
            return Results.Json(new { code = "public_access.port_in_use" }, statusCode: 409);
        });
    }

    // A deleted database takes its internet proxy with it.
    public static async Task RemoveProxiesAsync(IDockerClient docker, string targetId, CancellationToken ct)
    {
        var proxies = await docker.Containers.ListContainersAsync(new ContainersListParameters
        {
            All = true,
            Filters = new Dictionary<string, IDictionary<string, bool>> { ["label"] = new Dictionary<string, bool> { [$"{ProxyForLabel}={targetId}"] = true } }
        }, ct);
        foreach (var proxy in proxies) await RemoveQuietlyAsync(docker, proxy.ID);
    }

    // After an agent update, proxies still run the previous agent image: recreate them on the current one with the same
    // settings, so the old image can be cleaned up and proxy fixes reach them.
    public static async Task RefreshProxiesAsync(IDockerClient docker, IConfiguration configuration, CancellationToken ct)
    {
        var image = await OwnImageAsync(docker, configuration, ct);
        var proxies = await docker.Containers.ListContainersAsync(new ContainersListParameters
        {
            All = true,
            Filters = new Dictionary<string, IDictionary<string, bool>> { ["label"] = new Dictionary<string, bool> { [$"pitr.role={ProxyRoleLabel}"] = true } }
        }, ct);
        foreach (var proxy in proxies)
        {
            try
            {
                var inspect = await docker.Containers.InspectContainerAsync(proxy.ID, ct);
                // The database is gone (deleted outside the agent's delete route): its proxy goes too.
                if (proxy.Labels?.TryGetValue(ProxyForLabel, out var targetId) != true || !await ExistsAsync(docker, targetId!, ct))
                {
                    await RemoveQuietlyAsync(docker, proxy.ID);
                    continue;
                }
                if (inspect.Image == image) continue;
                await RemoveQuietlyAsync(docker, proxy.ID);
                await RecreateAsync(docker, inspect, image, ct);
                Console.WriteLine($"[public-access] proxy {inspect.Name.TrimStart('/')} moved to the current agent image");
            }
            catch (Exception ex) when (ex is DockerApiException or HttpRequestException)
            {
                Console.WriteLine($"[public-access] proxy {proxy.ID[..12]} refresh failed: {ex.Message}");
            }
        }
    }

    static async Task<ContainerInspectResponse?> InspectManagedTargetAsync(IDockerClient docker, string containerName, CancellationToken ct)
    {
        try
        {
            var target = await docker.Containers.InspectContainerAsync(containerName, ct);
            var labels = target.Config?.Labels;
            var managed = labels?.TryGetValue("pitr.managed", out var value) == true && value == "true"
                || target.Name.TrimStart('/').StartsWith("dunckops-", StringComparison.OrdinalIgnoreCase)
                || target.Name.TrimStart('/').StartsWith("db-pitr-", StringComparison.OrdinalIgnoreCase);
            var isProxy = labels?.TryGetValue("pitr.role", out var role) == true && role == ProxyRoleLabel;
            return managed && !isProxy ? target : null;
        }
        catch (DockerContainerNotFoundException) { return null; }
    }

    // The proxy joins the database's own user-defined network and reaches it by name; on the default bridge, by address.
    static (string? Network, string? Host) ProxyRoute(ContainerInspectResponse target)
    {
        var networks = target.NetworkSettings?.Networks;
        if (networks is null || networks.Count == 0) return (null, null);
        var custom = networks.FirstOrDefault(n => n.Key is not ("bridge" or "host" or "none"));
        if (custom.Key is not null) return (custom.Key, target.Name.TrimStart('/'));
        return networks.TryGetValue("bridge", out var bridge) && IPAddress.TryParse(bridge.IPAddress, out _)
            ? ("bridge", bridge.IPAddress) : (null, null);
    }

    static async Task<ContainerListResponse?> FindProxyAsync(IDockerClient docker, string targetId, CancellationToken ct) =>
        (await docker.Containers.ListContainersAsync(new ContainersListParameters
        {
            All = true,
            Filters = new Dictionary<string, IDictionary<string, bool>> { ["label"] = new Dictionary<string, bool> { [$"{ProxyForLabel}={targetId}"] = true } }
        }, ct)).FirstOrDefault();

    static async Task<PublicAccessState> DescribeAsync(IDockerClient docker, string proxyId, CancellationToken ct)
    {
        var inspect = await docker.Containers.InspectContainerAsync(proxyId, ct);
        int? port = null;
        if (inspect.HostConfig?.PortBindings?.TryGetValue($"{TcpProxy.ListenPort}/tcp", out var bindings) == true && bindings is { Count: > 0 }
            && int.TryParse(bindings[0].HostPort, out var bound)) port = bound;
        var allow = inspect.Config?.Env?.FirstOrDefault(e => e.StartsWith("PROXY_ALLOW=", StringComparison.Ordinal))?["PROXY_ALLOW=".Length..];
        return new PublicAccessState(true, port, string.IsNullOrWhiteSpace(allow) ? null : allow, inspect.State?.Running == true);
    }

    static async Task<string> OwnImageAsync(IDockerClient docker, IConfiguration configuration, CancellationToken ct)
    {
        foreach (var self in new[] { System.Environment.MachineName, "dunckops-docker-agent" })
        {
            try { return (await docker.Containers.InspectContainerAsync(self, ct)).Image; }
            catch (DockerContainerNotFoundException) { }
        }
        var owner = configuration["DUNCKOPS_REGISTRY_OWNER"] ?? "dunck01";
        return $"ghcr.io/{owner}/dunckops-docker-agent:{configuration["DUNCKOPS_VERSION"] ?? "latest"}";
    }

    static async Task RecreateAsync(IDockerClient docker, ContainerInspectResponse previous, string image, CancellationToken ct)
    {
        try
        {
            var created = await docker.Containers.CreateContainerAsync(new CreateContainerParameters(previous.Config)
            {
                Name = previous.Name.TrimStart('/'), Image = image, HostConfig = previous.HostConfig
            }, ct);
            await docker.Containers.StartContainerAsync(created.ID, new ContainerStartParameters(), ct);
        }
        catch (DockerApiException ex)
        {
            Console.WriteLine($"[public-access] could not recreate proxy {previous.Name.TrimStart('/')}: {ex.Message}");
        }
    }

    static async Task<bool> ExistsAsync(IDockerClient docker, string id, CancellationToken ct)
    {
        try { await docker.Containers.InspectContainerAsync(id, ct); return true; }
        catch (DockerContainerNotFoundException) { return false; }
    }

    static async Task RemoveQuietlyAsync(IDockerClient docker, string id)
    {
        try { await docker.Containers.RemoveContainerAsync(id, new ContainerRemoveParameters { Force = true }); }
        catch (DockerContainerNotFoundException) { }
    }
}
