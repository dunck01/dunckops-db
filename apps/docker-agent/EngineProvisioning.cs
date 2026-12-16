using Docker.DotNet;
using Docker.DotNet.Models;
using MongoDB.Bson;
using MongoDB.Driver;
using MySqlConnector;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

internal static partial class EngineProvisioning
{
    private static string? Label(IDictionary<string, string>? labels, string key) => labels?.TryGetValue(key, out var value) == true ? value : null;
    internal sealed record CleanupRequest(string ContainerId, string VolumeName, string OperationId, Guid CompanyId);

    private static bool Owned(IDictionary<string, string>? labels, Guid companyId, string operation) => labels != null
        && labels.TryGetValue("pitr.company-id", out var company) && company == companyId.ToString("D")
        && labels.TryGetValue("pitr.provision-operation", out var owner) && owner == operation;

    private static readonly SemaphoreSlim PortAllocationGate = new(1, 1);
    private static readonly HashSet<int> InFlightHostPorts = new();

    // Fixed host port outside Linux's default ephemeral range (32768-60999) and PG's 23000-23999 range,
    // so container restarts, bootstrap restarts (Cassandra) and host reboots keep the exact same published port.
    // Serialized via PortAllocationGate + InFlightHostPorts so concurrent creations on local or remote agents
    // never pick the same port, while also inspecting stopped containers' HostConfig.PortBindings and host TCP listeners.
    private static async Task<int> ReserveAvailableHostPortAsync(IDockerClient docker, HashSet<int> excludedPorts, CancellationToken ct)
    {
        await PortAllocationGate.WaitAsync(ct);
        try
        {
            var used = new HashSet<int>(excludedPorts);
            foreach (var inFlight in InFlightHostPorts) used.Add(inFlight);

            try
            {
                foreach (var ep in System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners())
                {
                    if (ep.Port is > 0 and <= 65535) used.Add(ep.Port);
                }
            }
            catch { }

            try
            {
                var containers = await docker.Containers.ListContainersAsync(new ContainersListParameters { All = true }, ct);
                foreach (var container in containers)
                {
                    if (container.Ports != null)
                    {
                        foreach (var p in container.Ports)
                        {
                            if (p.PublicPort is > 0 and <= 65535) used.Add(p.PublicPort);
                        }
                    }
                    // Stopped containers (including PostgreSQL and other native DBs) may report empty container.Ports
                    // even though their fixed HostConfig.PortBindings are still reserved for the next start.
                    if (!string.Equals(container.State, "running", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            var inspected = await docker.Containers.InspectContainerAsync(container.ID, ct);
                            var bindings = inspected.HostConfig?.PortBindings;
                            if (bindings != null)
                            {
                                foreach (var list in bindings.Values)
                                {
                                    if (list == null) continue;
                                    foreach (var b in list)
                                    {
                                        if (int.TryParse(b.HostPort, out var boundPort) && boundPort is > 0 and <= 65535)
                                            used.Add(boundPort);
                                    }
                                }
                            }
                        }
                        catch (DockerApiException) { }
                    }
                }
            }
            catch (DockerApiException) { }

            for (var i = 0; i < 200; i++)
            {
                var candidate = Random.Shared.Next(24000, 32000);
                if (!used.Contains(candidate))
                {
                    InFlightHostPorts.Add(candidate);
                    return candidate;
                }
            }
            for (var port = 24000; port < 32000; port++)
            {
                if (!used.Contains(port))
                {
                    InFlightHostPorts.Add(port);
                    return port;
                }
            }
            throw new ProvisioningFailure("provisioning.no_available_host_port");
        }
        finally
        {
            PortAllocationGate.Release();
        }
    }

    private static async Task ReleaseInFlightHostPortAsync(int port)
    {
        if (port <= 0) return;
        await PortAllocationGate.WaitAsync();
        try { InFlightHostPorts.Remove(port); }
        finally { PortAllocationGate.Release(); }
    }

    public static void MapCleanup(WebApplication app)
    {
        app.MapGet("/api/engine-instances/capabilities", async (Guid? companyId, IDockerClient docker, CancellationToken ct) =>
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(45));
            await ResolveProvisioningNetworkAsync(docker, app.Configuration, deadline.Token);
            var allowPull = AllowImagePull(app.Configuration);
            var copyVersions = new Dictionary<string, List<string>> { ["mysql"] = [], ["mariadb"] = [], ["mongodb"] = [] };
            foreach (var engine in copyVersions.Keys)
            {
                var families = engine switch
                {
                    "mysql" => new[] { "8.0", "8.4" },
                    "mariadb" => new[] { "10.11", "11.4" },
                    "mongodb" => new[] { "7.0", "8.0", "8.2" },
                    _ => Array.Empty<string>()
                };
                foreach (var family in families)
                {
                    if (allowPull)
                    {
                        copyVersions[engine].Add(family);
                    }
                    else
                    {
                        var customImage = engine == "mongodb" ? $"mongo:{family}" : CopyRuntimeImage(app.Configuration, engine, family);
                        var officialImage = engine == "mongodb" ? $"mongo:{family}" : $"{engine}:{family}";
                        try
                        {
                            await docker.Images.InspectImageAsync(customImage, deadline.Token);
                            copyVersions[engine].Add(family);
                        }
                        catch (DockerImageNotFoundException)
                        {
                            try
                            {
                                await docker.Images.InspectImageAsync(officialImage, deadline.Token);
                                copyVersions[engine].Add(family);
                            }
                            catch (DockerImageNotFoundException) { }
                        }
                    }
                }
            }

            // A new empty database is only offered in versions covered by automatic protection
            // (EngineInitialProtectionJobs.Supported): never create an unprotected database by default.
            string[] mysqlVersions = ["8.4"];
            string[] mariadbVersions = ["11.4"];
            string[] mongoVersions = ["8.0", "8.2"];
            var mysqlEmpty = true;
            var mariadbEmpty = true;
            var mongoEmpty = true;

            var missingImages = new Dictionary<string, List<string>> { ["mysql"] = [], ["mariadb"] = [], ["mongodb"] = [] };
            if (!allowPull)
            {
                var installedMysql = new List<string>();
                foreach (var ver in mysqlVersions)
                {
                    try { await docker.Images.InspectImageAsync($"mysql:{(ver == "8.4" ? "8.4.11" : ver)}", deadline.Token); installedMysql.Add(ver); }
                    catch (DockerImageNotFoundException) { missingImages["mysql"].Add($"mysql:{(ver == "8.4" ? "8.4.11" : ver)}"); }
                }
                mysqlVersions = [.. installedMysql];
                mysqlEmpty = mysqlVersions.Length > 0;
                copyVersions["mysql"] = copyVersions["mysql"].Where(f => installedMysql.Contains(f)).ToList();

                var installedMariadb = new List<string>();
                foreach (var ver in mariadbVersions)
                {
                    try { await docker.Images.InspectImageAsync($"mariadb:{(ver == "11.4" ? "11.4.13" : ver)}", deadline.Token); installedMariadb.Add(ver); }
                    catch (DockerImageNotFoundException) { missingImages["mariadb"].Add($"mariadb:{(ver == "11.4" ? "11.4.13" : ver)}"); }
                }
                mariadbVersions = [.. installedMariadb];
                mariadbEmpty = mariadbVersions.Length > 0;
                copyVersions["mariadb"] = copyVersions["mariadb"].Where(f => installedMariadb.Contains(f)).ToList();

                var installedMongo = new List<string>();
                foreach (var ver in mongoVersions)
                {
                    try { await docker.Images.InspectImageAsync($"mongo:{ver}", deadline.Token); installedMongo.Add(ver); }
                    catch (DockerImageNotFoundException) { missingImages["mongodb"].Add($"mongo:{ver}"); }
                }
                mongoVersions = [.. installedMongo];
                mongoEmpty = mongoVersions.Length > 0;
                copyVersions["mongodb"] = copyVersions["mongodb"].Where(f => installedMongo.Contains(f)).ToList();

                // Without the DunckOps protection runtimes a new database would stay unprotected,
                // so empty provisioning is only offered when they are loaded too.
                var physical = bool.TryParse(app.Configuration["PHYSICAL_SNAPSHOTS_ENABLED"], out var snapshots) && snapshots;
                foreach (var engine in new[] { "mysql", "mariadb", "mongodb" })
                {
                    var keys = new List<string> { "ENGINE_ARTIFACTS_RUNTIME_IMAGE",
                        engine switch { "mysql" => "MYSQL_OPERATIONS_RUNTIME_IMAGE", "mariadb" => "MARIADB_OPERATIONS_RUNTIME_IMAGE", _ => "MONGO_OPERATIONS_RUNTIME_IMAGE" } };
                    if (physical && engine is "mysql" or "mariadb") keys.Add(engine.ToUpperInvariant() + "_SNAPSHOT_RUNTIME_IMAGE");
                    var runtimeMissing = false;
                    foreach (var key in keys)
                    {
                        var image = app.Configuration[key];
                        if (string.IsNullOrWhiteSpace(image)) continue;
                        try { await docker.Images.InspectImageAsync(image, deadline.Token); }
                        catch (DockerImageNotFoundException) { missingImages[engine].Add(image); runtimeMissing = true; }
                    }
                    if (!runtimeMissing) continue;
                    if (engine == "mysql") mysqlEmpty = false;
                    else if (engine == "mariadb") mariadbEmpty = false;
                    else mongoEmpty = false;
                }
            }

            // Cassandra is a public engine: offered whenever public engine operations are enabled, like MySQL/MariaDB/MongoDB.
            var cassandraOptIn = bool.TryParse(app.Configuration["MULTI_ENGINE_OPERATIONS_ENABLED"], out var cassandraFlag) && cassandraFlag;
            var cassandraMissing = new List<string>();
            var cassandraImage = CassandraImage(app.Configuration, "5.0");
            if (cassandraOptIn && !allowPull)
            {
                try { await docker.Images.InspectImageAsync(cassandraImage, deadline.Token); }
                catch (DockerImageNotFoundException) { cassandraMissing.Add(cassandraImage); }
            }
            foreach (var key in new[] { "ENGINE_ARTIFACTS_RUNTIME_IMAGE", "CASSANDRA_OPERATIONS_RUNTIME_IMAGE" })
            {
                var image = app.Configuration[key];
                if (!cassandraOptIn || allowPull || string.IsNullOrWhiteSpace(image)) continue;
                try { await docker.Images.InspectImageAsync(image, deadline.Token); }
                catch (DockerImageNotFoundException) { cassandraMissing.Add(image); }
            }

            return Results.Ok(new
            {
                cassandra = new { versions = cassandraOptIn ? new[] { "5.0" } : Array.Empty<string>(),
                    emptyProvisioning = cassandraOptIn && cassandraMissing.Count == 0, logicalCopy = false,
                    copyVersions = Array.Empty<string>(), copyScope = "none", schemaModules = false, productionReady = false,
                    reason = cassandraOptIn ? "Apache Cassandra 5.0 single-node; snapshot nodetool e commitlog archiving." : "engine.dormant",
                    imagePullAllowed = allowPull, missingImages = cassandraMissing },
                mysql = new { versions = mysqlVersions, emptyProvisioning = mysqlEmpty, logicalCopy = copyVersions["mysql"].Count > 0,
                    copyVersions = copyVersions["mysql"], copyScope = "single-database-innodb-base-tables", schemaModules = false,
                    reason = "Somente tabelas InnoDB; exige mesma familia/major.minor nativa e collations suportadas.",
                    imagePullAllowed = allowPull, missingImages = missingImages["mysql"] },
                mariadb = new { versions = mariadbVersions, emptyProvisioning = mariadbEmpty, logicalCopy = copyVersions["mariadb"].Count > 0,
                    copyVersions = copyVersions["mariadb"], copyScope = "single-database-innodb-base-tables", schemaModules = false,
                    reason = "Somente InnoDB; sem views, triggers, rotinas, eventos ou referencias entre bancos.",
                    imagePullAllowed = allowPull, missingImages = missingImages["mariadb"] },
                mongodb = new { versions = mongoVersions, emptyProvisioning = mongoEmpty, logicalCopy = copyVersions["mongodb"].Count > 0,
                    copyVersions = copyVersions["mongodb"], copyScope = "single-database", schemaModules = false,
                    reason = "Copia logica via mongodump e mongorestore em container efemero.",
                    imagePullAllowed = allowPull, missingImages = missingImages["mongodb"] }
            });
        });
        app.MapPost("/api/engine-instances/cleanup", async (CleanupRequest request, IDockerClient client, CancellationToken ct) =>
        {
            if (request.CompanyId == Guid.Empty || !Guid.TryParseExact(request.OperationId, "N", out _))
                return Results.BadRequest();
            try
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                await CleanupOwnedTargetAsync(client, request.ContainerId, request.VolumeName,
                    request.CompanyId, request.OperationId, deadline.Token);
                return Results.NoContent();
            }
            catch (ProvisioningFailure) { return Results.StatusCode(403); }
        });
    }

    private static async Task CleanupOwnedTargetAsync(IDockerClient docker, string? containerId, string? volumeName,
        Guid companyId, string operation, CancellationToken ct)
    {
        if (containerId != null)
        {
            try
            {
                var container = await docker.Containers.InspectContainerAsync(containerId, ct);
                if (!Owned(container.Config.Labels, companyId, operation)
                    || (volumeName != null && !container.Mounts.Any(m => m.Name == volumeName)))
                    throw new ProvisioningFailure("cleanup_ownership_mismatch");
                await docker.Containers.RemoveContainerAsync(containerId, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, ct);
            }
            catch (DockerContainerNotFoundException) { }
        }
        if (volumeName != null)
        {
            try
            {
                var volume = await docker.Volumes.InspectAsync(volumeName, ct);
                if (!Owned(volume.Labels, companyId, operation)) throw new ProvisioningFailure("cleanup_ownership_mismatch");
                await docker.Volumes.RemoveAsync(volumeName, false, ct);
            }
            catch (DockerApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { }
        }
    }

    public static async Task<IResult> CreateAsync(CreateEngineInstanceRequest request, IDockerClient docker,
        IConfiguration configuration, CancellationToken cancellationToken)
    {
        var engine = request.Engine?.Trim().ToLowerInvariant();
        var wantsCopy = !string.IsNullOrWhiteSpace(request.SourceConnectionString);
        if (wantsCopy && engine is not ("mysql" or "mariadb" or "mongodb"))
            return Results.Json(new { code = "provisioning.logical_copy_unavailable",
                error = "Copia consistente desta engine nao disponivel. Nenhum destino foi criado." }, statusCode: 422);
        if (request.CompanyId == Guid.Empty || string.IsNullOrWhiteSpace(request.Password)
            || string.IsNullOrWhiteSpace(request.Username) || request.Password.Length > 128 || request.Password.Contains('\0')
            || !Regex.IsMatch(request.Username, @"^[a-zA-Z0-9_][a-zA-Z0-9_$-]{0,31}$")
            || !Regex.IsMatch(request.Name ?? "", @"^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,62}$")
            || !Regex.IsMatch(request.DatabaseName ?? "", @"^[a-zA-Z0-9_][a-zA-Z0-9_-]{0,63}$")
            || request.DatabaseName?.ToLowerInvariant() is "mysql" or "sys" or "information_schema" or "performance_schema" or "admin" or "config" or "local" or "master" or "tempdb" or "model" or "msdb")
            return Results.Json(new { code = "provisioning.invalid_request" }, statusCode: 422);
        if (engine == "cassandra" && (!ValidCassandraIdentifiers(request.Username, request.DatabaseName) || request.Password.Any(char.IsControl)
            || request.Password.Length < 12))
            return Results.Json(new { code = "provisioning.cassandra_invalid_request" }, statusCode: 422);
        var binding = configuration["ENGINE_PROVISIONING_BIND_ADDRESS"] ?? "127.0.0.1";
        if (!IPAddress.TryParse(binding, out var bindAddress))
            return Results.Json(new { code = "provisioning.invalid_bind_address" }, statusCode: 422);

        if (request.OperationId == Guid.Empty) return Results.BadRequest();
        var operation = (request.OperationId ?? Guid.NewGuid()).ToString("N");
        var volumeName = $"dunckops-{engine}-{operation}";
        var labels = new Dictionary<string, string>
        {
            ["pitr.managed"] = "true", ["pitr.engine"] = engine!, ["pitr.company-id"] = request.CompanyId.ToString("D"),
            ["pitr.provision-operation"] = operation, ["pitr.role"] = "database"
        };
        string? containerId = null;
        var volumeCreated = false;
        MySqlCopySource? source = null;
        MongoCopySource? mongoSource = null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(30));
        var ct = deadline.Token;
        try
        {
            var existing = await docker.Containers.ListContainersAsync(new ContainersListParameters { All = true }, ct);
            if (existing.FirstOrDefault(c => c.Names.Contains("/" + request.Name)) is { } collision)
            {
                var owner = await docker.Containers.InspectContainerAsync(collision.ID, ct);
                var inventory = await docker.Volumes.ListAsync(new(), ct);
                var noOwnedResources = !Owned(owner.Config.Labels, request.CompanyId, operation)
                    && inventory.Volumes?.Any(v => v.Name == volumeName) != true;
                return Results.Json(new { code = "provisioning.name_collision", operationId = operation, cleanupCompleted = noOwnedResources }, statusCode: 409);
            }
            if (engine == "cassandra")
            {
                await EnsureCassandraMemoryAsync(configuration, ct);
                if (new DriveInfo("/").AvailableFreeSpace < 4L * 1024 * 1024 * 1024)
                    throw new ProvisioningFailure("cassandra_insufficient_disk");
            }
            var network = await ResolveProvisioningNetworkAsync(docker, configuration, ct);
            await RuntimeImageCache.PrepareEngineAsync(docker, configuration, engine!, ct);
            if (wantsCopy)
            {
                if (engine is "mysql" or "mariadb")
                    source = await PreflightMySqlCopyAsync(engine!, request.SourceConnectionString!, docker, configuration, labels, network, ct);
                else if (engine == "mongodb")
                    mongoSource = await PreflightMongoCopyAsync(request.SourceConnectionString!, docker, configuration, labels, network, ct);
            }
            var version = source?.Family ?? mongoSource?.Family ?? request.Version?.Trim();
            version = string.IsNullOrWhiteSpace(version) ? engine switch
            { "mysql" => "8.4", "mariadb" => "11.4", "mongodb" => "8.0", "cassandra" => "5.0", _ => "" } : version;
            var supported = engine switch
            {
                "mysql" => Regex.IsMatch(version, @"^8\.(0|4)(\.\d+)?$"),
                "mariadb" => Regex.IsMatch(version, @"^(10\.11|11\.4)(\.\d+)?$"),
                "mongodb" => Regex.IsMatch(version, @"^(?:[678]\.0|8\.2)(\.\d+)?$"),
                "cassandra" => Regex.IsMatch(version, @"^5\.0(\.\d+)?$"),
                _ => false
            };
            if (!supported) throw new ProvisioningFailure("unsupported_target_version");
            var imageVersion = (engine, version) switch
            { ("mysql", "8.4") => "8.4.11", ("mariadb", "11.4") => "11.4.13", _ => version };
            var image = engine == "cassandra" ? CassandraImage(configuration, version)
                : $"{(engine == "mongodb" ? "mongo" : engine)}:{imageVersion}";
            var internalPort = engine switch { "mongodb" => 27017, "cassandra" => 9042, _ => 3306 };
            var adminPassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)) + "aA1!";
            try { await docker.Images.InspectImageAsync(image, ct); }
            catch (DockerImageNotFoundException)
            {
                if (!AllowImagePull(configuration))
                    throw new ProvisioningFailure("target_image_unavailable_offline");
                await docker.Images.CreateImageAsync(new ImagesCreateParameters { FromImage = image }, null, new Progress<JSONMessage>(), ct);
            }
            var volumes = await docker.Volumes.ListAsync(new VolumesListParameters(), ct);
            if (volumes.Volumes?.Any(v => v.Name == volumeName) == true) throw new ProvisioningFailure("new_volume_collision");
            var volume = await docker.Volumes.CreateAsync(new VolumesCreateParameters { Name = volumeName, Labels = labels }, ct);
            if (!Owned(volume.Labels, request.CompanyId, operation)) throw new ProvisioningFailure("new_volume_ownership_unverified");
            volumeCreated = true;
            var env = new List<string>();
            if (engine == "mongodb")
            {
                env.Add($"MONGO_INITDB_ROOT_USERNAME={request.Username}");
                env.Add($"MONGO_INITDB_ROOT_PASSWORD_FILE={BootstrapSecretPath}");
            }
            else if (engine == "cassandra")
            {
                env.AddRange(CassandraEnvironment(configuration, operation));
            }
            else
            {
                var prefix = engine == "mysql" ? "MYSQL" : "MARIADB";
                env.Add($"{prefix}_ROOT_PASSWORD_FILE={BootstrapSecretPath}"); env.Add($"{prefix}_ROOT_HOST=%");
                env.Add($"{prefix}_DATABASE={request.DatabaseName}");
            }
            var hostPort = 0;
            var triedPorts = new HashSet<int>();
            for (var attempt = 0; attempt < 10; attempt++)
            {
                var candidatePort = await ReserveAvailableHostPortAsync(docker, triedPorts, ct);
                triedPorts.Add(candidatePort);
                try
                {
                    var created = await docker.Containers.CreateContainerAsync(new CreateContainerParameters
                    {
                        Name = request.Name, Image = image, Env = env, Labels = labels,
                        Entrypoint = engine == "cassandra" ? CassandraEntrypoint(configuration) : BootstrapEntrypoint(engine!, operation), Cmd = [],
                        OpenStdin = engine != "cassandra", StdinOnce = engine != "cassandra", AttachStdin = engine != "cassandra",
                        ExposedPorts = new Dictionary<string, EmptyStruct> { [$"{internalPort}/tcp"] = default },
                        HostConfig = new HostConfig
                        {
                            NetworkMode = network,
                            // A remote server's Docker runs without a default bridge, so host-gateway cannot be derived there.
                            ExtraHosts = RemoteAgentDefaults.IsRemote(configuration) ? null : ["host.docker.internal:host-gateway"],
                            Tmpfs = new Dictionary<string, string> { ["/run/engine-provisioning"] = "rw,noexec,nosuid,size=1m,mode=0700" },
                            PortBindings = new Dictionary<string, IList<PortBinding>>
                            { [$"{internalPort}/tcp"] = new List<PortBinding> { new() { HostIP = binding, HostPort = candidatePort.ToString(System.Globalization.CultureInfo.InvariantCulture) } } },
                            Mounts = new List<Mount> { new() { Type = "volume", Source = volumeName,
                                Target = engine == "mongodb" ? "/data/db" : engine == "cassandra" ? CassandraDataPath : "/var/lib/mysql" } }
                        }
                    }, ct);
                    containerId = created.ID;
                    // Cassandra receives no secret at start: the default role is replaced over CQL after boot.
                    if (engine == "cassandra" ? !await docker.Containers.StartContainerAsync(containerId, new ContainerStartParameters(), ct)
                        : !await StartProtectedTargetAsync(docker, containerId, engine == "mongodb" ? request.Password : adminPassword, ct))
                        throw new ProvisioningFailure("target_start_failed");
                    break;
                }
                catch (DockerApiException ex) when (attempt < 9 &&
                    (ex.Message.Contains("port is already allocated", StringComparison.OrdinalIgnoreCase)
                     || ex.Message.Contains("address already in use", StringComparison.OrdinalIgnoreCase)))
                {
                    if (containerId != null)
                    {
                        await CleanupOwnedTargetAsync(docker, containerId, null, request.CompanyId, operation, ct);
                        containerId = null;
                    }
                }
                finally
                {
                    await ReleaseInFlightHostPortAsync(candidatePort);
                }
            }
            var inspect = await docker.Containers.InspectContainerAsync(containerId!, ct);
            if (inspect.NetworkSettings.Ports is null
                || !inspect.NetworkSettings.Ports.TryGetValue($"{internalPort}/tcp", out var publishedPorts)
                || publishedPorts is not { Count: 1 }
                || !int.TryParse(publishedPorts[0].HostPort, out hostPort) || hostPort is < 1 or > 65535
                || !IPAddress.TryParse(publishedPorts[0].HostIP, out var publishedAddress)
                || !publishedAddress.Equals(bindAddress))
                throw new ProvisioningFailure("provisioning.port_binding_not_confirmed");
            var runtimeHost = inspect.NetworkSettings.Networks.Values.Single(n => n.NetworkID == network).IPAddress;
            var publishedHost = bindAddress.Equals(IPAddress.Any) ? "127.0.0.1"
                : bindAddress.Equals(IPAddress.IPv6Any) ? "::1" : bindAddress.ToString();
            var host = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? publishedHost : runtimeHost;
            var connectPort = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? hostPort : internalPort;
            if (engine is "mysql" or "mariadb")
            {
                await BootstrapMySqlPrincipalAsync(request, host, connectPort, adminPassword, docker, containerId!, ct);
                if (request.Username == "root") adminPassword = request.Password;
            }
            var actualVersion = engine == "cassandra" ? await BootstrapCassandraAsync(request, host, connectPort, docker, containerId!, ct)
                : await WaitForNativeDatabaseAsync(request, engine!, host, connectPort, docker, containerId!, ct);
            CopyProof? proof = null;
            if (source != null)
            {
                var normalizedTarget = actualVersion.StartsWith("5.5.5-", StringComparison.Ordinal) ? actualVersion[6..] : actualVersion;
                if (!normalizedTarget.StartsWith(source.Family + ".", StringComparison.Ordinal)
                    || (actualVersion.Contains("MariaDB", StringComparison.OrdinalIgnoreCase) != (engine == "mariadb")))
                    throw new ProvisioningFailure("native_target_family_mismatch");
                proof = await ImportMySqlCopyAsync(source, engine!, host, connectPort, runtimeHost, adminPassword, request, docker, labels, network, ct);
                actualVersion = await WaitForNativeDatabaseAsync(request, engine!, host, connectPort, docker, containerId!, ct);
            }
            else if (mongoSource != null)
            {
                proof = await ImportMongoCopyAsync(mongoSource, host, connectPort, runtimeHost, request, docker, labels, network, ct);
                actualVersion = await WaitForNativeDatabaseAsync(request, engine!, host, connectPort, docker, containerId!, ct);
            }
            if (engine != "cassandra") await RemoveBootstrapSecretAsync(docker, containerId!, request.CompanyId, operation, ct);
            // Come back after a host reboot like the control plane does. Only now, so Docker never restarts a half-provisioned node;
            // a host that cannot update the policy keeps today's behaviour instead of failing a provisioned database.
            try { await docker.Containers.UpdateContainerAsync(containerId!, new ContainerUpdateParameters { RestartPolicy = new() { Name = RestartPolicyKind.UnlessStopped } }, ct); }
            catch (DockerApiException) { }
            // Re-inspect after bootstrap (e.g. Cassandra phase-2 restart) so the reported host port is always confirmed live.
            var finalInspect = await docker.Containers.InspectContainerAsync(containerId!, ct);
            if (finalInspect.NetworkSettings.Ports is not null
                && finalInspect.NetworkSettings.Ports.TryGetValue($"{internalPort}/tcp", out var finalPublishedPorts)
                && finalPublishedPorts is { Count: 1 }
                && int.TryParse(finalPublishedPorts[0].HostPort, out var confirmedPort) && confirmedPort is >= 1 and <= 65535)
            {
                hostPort = confirmedPort;
            }
            return Results.Ok(new { containerId, containerName = request.Name, hostPort, internalPort, engine, image,
                databaseName = request.DatabaseName, username = request.Username, targetVersion = actualVersion,
                copyCompleted = proof != null, sourceVersion = source?.Version ?? mongoSource?.Version, copyProof = proof,
                volumeName, operationId = operation, bindAddress = binding, productionReady = false });
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("[engine-provisioning] engine={0} operation={1} type={2} stack={3}",
                engine, operation, error.GetType().FullName, error.StackTrace);
            if (error is DockerApiException dockerError)
                Console.Error.WriteLine("[engine-provisioning-docker] status={0}", dockerError.StatusCode);
            var cleaned = error is not ProvisioningFailure { CleanupIncomplete: true };
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            try
            {
                if (error is ProvisioningFailure { PreserveTarget: true }) cleaned = false;
                else await CleanupOwnedTargetAsync(docker, containerId, volumeCreated ? volumeName : null, request.CompanyId, operation, cleanup.Token);
            }
            catch { cleaned = false; }
            var code = error is ProvisioningFailure failure ? failure.Code
                : error is MySqlException ? "source_or_target_native_authentication_failed"
                : error is DockerImageNotFoundException ? "runtime_unavailable"
                : error is OperationCanceledException ? "provisioning_timeout_or_cancelled" : "native_validation_failed";
            return Results.Json(new { code = "provisioning." + code, cleanupCompleted = cleaned, operationId = operation,
                error = "Provisionamento nao confirmado. Consulte capacidades, versao, permissoes e runtime nativo; nenhuma copia foi declarada concluida." }, statusCode: 422);
        }
        finally
        {
            if (source != null) await source.DisposeAsync();
            if (mongoSource != null) await mongoSource.DisposeAsync();
        }
    }

    private static async Task<string> WaitForNativeDatabaseAsync(CreateEngineInstanceRequest request,
        string engine, string host, int port, IDockerClient docker, string id, CancellationToken ct)
    {
        using var ready = CancellationTokenSource.CreateLinkedTokenSource(ct);
        ready.CancelAfter(TimeSpan.FromMinutes(5));
        while (true)
        {
            ready.Token.ThrowIfCancellationRequested();
            await EnsureTargetRunningAsync(docker, id, ready.Token);
            try
            {
                if (engine == "mongodb")
                {
                    using var mongo = new MongoClient(new MongoClientSettings
                    {
                        Server = new MongoServerAddress(host, port),
                        DirectConnection = true,
                        Credential = MongoCredential.CreateCredential("admin", request.Username, request.Password),
                        ServerSelectionTimeout = TimeSpan.FromSeconds(3), ConnectTimeout = TimeSpan.FromSeconds(3)
                    });
                    try
                    {
                        await mongo.GetDatabase("admin").RunCommandAsync<BsonDocument>(new BsonDocument("replSetInitiate", BsonNull.Value), cancellationToken: ready.Token);
                    }
                    catch (Exception)
                    {
                        // Replica set already initialized or transitioning
                    }
                    var hello = await mongo.GetDatabase("admin").RunCommandAsync<BsonDocument>(new BsonDocument("hello", 1), cancellationToken: ready.Token);
                    if (!hello.GetValue("isWritablePrimary", false).AsBoolean)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(2), ready.Token);
                        continue;
                    }
                    var admin = mongo.GetDatabase("admin");
                    try
                    {
                        await admin.RunCommandAsync<BsonDocument>(new BsonDocument
                        {
                            ["createRole"] = "dunckopsRollbackMonitor",
                            ["privileges"] = new BsonArray { new BsonDocument
                            {
                                ["resource"] = new BsonDocument { ["db"] = "local", ["collection"] = "system.rollback.id" },
                                ["actions"] = new BsonArray { "find" }
                            } },
                            ["roles"] = new BsonArray()
                        }, cancellationToken: ready.Token);
                    }
                    catch (MongoCommandException error) when (error.Code == 51002) { /* Role already exists. */ }
                    await admin.RunCommandAsync<BsonDocument>(new BsonDocument
                    {
                        ["grantRolesToUser"] = request.Username,
                        ["roles"] = new BsonArray { new BsonDocument { ["role"] = "dunckopsRollbackMonitor", ["db"] = "admin" } }
                    }, cancellationToken: ready.Token);
                    await mongo.GetDatabase(request.DatabaseName).RunCommandAsync<BsonDocument>(new BsonDocument("ping", 1), cancellationToken: ready.Token);
                    var info = await mongo.GetDatabase("admin").RunCommandAsync<BsonDocument>(new BsonDocument("buildInfo", 1), cancellationToken: ready.Token);
                    return info["version"].AsString;
                }
                var builder = new MySqlConnectionStringBuilder { Server = host, Port = (uint)port, Database = request.DatabaseName,
                    UserID = request.Username, Password = request.Password, ConnectionTimeout = 3, DefaultCommandTimeout = 5, Pooling = false };
                await using var connection = new MySqlConnection(builder.ConnectionString);
                await connection.OpenAsync(ready.Token);
                await using var command = new MySqlCommand("SELECT VERSION(), DATABASE(), CURRENT_USER()", connection);
                await using var reader = await command.ExecuteReaderAsync(ready.Token);
                if (!await reader.ReadAsync(ready.Token) || reader.GetString(1) != request.DatabaseName
                    || !reader.GetString(2).StartsWith(request.Username + "@", StringComparison.Ordinal))
                    throw new ProvisioningFailure("requested_principal_unverified");
                return reader.GetString(0);
            }
            catch (Exception error) when (!ready.IsCancellationRequested && error is MySqlException or MongoException or TimeoutException)
            { await Task.Delay(TimeSpan.FromSeconds(2), ready.Token); }
        }
    }
}
