using Docker.DotNet;
using Docker.DotNet.Models;
using Microsoft.AspNetCore.Mvc;
using System.Collections.Concurrent;
using System.Formats.Tar;
using System.IO;
using System.Linq;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

// Proxy mode: the same image runs the internet proxy of one database (EngineProvisioning.PublicAccess.cs).
if (args is ["tcp-proxy", ..])
    return await TcpProxy.RunAsync();

var builder = WebApplication.CreateBuilder(args);

// Explicit file mode avoids exposing a per-agent key in Docker environment metadata.
var agentKeyFile = builder.Configuration["AGENT_KEY_FILE"];
if (!string.IsNullOrEmpty(agentKeyFile))
{
    if (!string.IsNullOrEmpty(builder.Configuration["AGENT_KEY"]))
        throw new InvalidOperationException("Configure either an agent key or an agent key file, not both.");
    builder.Configuration["AGENT_KEY"] = AgentKeyFile.Read(agentKeyFile);
}

RemoteAgentDefaults.Apply(builder.Configuration);

// Bind address is configurable so local development can keep the Docker API private.
var port = builder.Configuration["PORT"] ?? "8080";
var bindAddress = builder.Configuration["DOCKER_AGENT_BIND_ADDRESS"] ?? "*";
builder.WebHost.UseUrls($"http://{bindAddress}:{port}");

builder.Services.AddSingleton<IDockerClient>(sp =>
{
    var os = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "npipe://./pipe/docker_engine" : "unix:///var/run/docker.sock";
    return new DockerClientConfiguration(new Uri(os)).CreateClient();
});
builder.Services.AddHttpClient();
builder.Services.AddSingleton<PhysicalSnapshots>();
builder.Services.AddSingleton<MySqlOperations>();
builder.Services.AddSingleton<MongoOperations>();
builder.Services.AddSingleton<CassandraOperations>();
builder.Services.AddSingleton<EngineRegistration>();
builder.Services.AddSingleton<EngineArtifacts>();
builder.Services.AddSingleton<LogicalBackups>();
builder.Services.AddSingleton<SystemUpdates>();
builder.Services.AddSingleton<AgentMaintenanceGate>();

var app = builder.Build();
var allowAnyContainer = string.Equals(
    app.Configuration["DOCKER_ALLOW_ANY_CONTAINER"] ?? app.Configuration["DockerAllowAnyContainer"],
    "true",
    StringComparison.OrdinalIgnoreCase);
var backupRuntimeImage = app.Configuration["BACKUP_RUNTIME_IMAGE"] ?? "dunckops-backup-runtime:latest";
var postgresRuntimeImagePrefix = app.Configuration["POSTGRES_RUNTIME_IMAGE_PREFIX"] ?? "dunckops-postgres-runtime";
var backupRuntimeNetwork = app.Configuration["BACKUP_RUNTIME_NETWORK"]
    ?? app.Configuration["ENGINE_PROVISIONING_NETWORK"];
// Same rule as the other engines: databases listen only on this server unless the operator opts in.
var postgresBindAddress = app.Configuration["ENGINE_PROVISIONING_BIND_ADDRESS"] is { Length: > 0 } configuredBind ? configuredBind.Trim() : "127.0.0.1";
if (!System.Net.IPAddress.TryParse(postgresBindAddress, out _))
    throw new InvalidOperationException("ENGINE_PROVISIONING_BIND_ADDRESS must be an IP address.");
var localBackupVolume = app.Configuration["DUNCKOPS_LOCAL_BACKUP_VOLUME"] ?? "dunckops-local-backups";
var agentKey = app.Configuration["AGENT_KEY"];
TimeSpan BackupRuntimeTimeout()
{
    var raw = app.Configuration["BACKUP_RUNTIME_TIMEOUT_MINUTES"];
    if (int.TryParse(raw, out var minutes))
    {
        return minutes <= 0 ? Timeout.InfiniteTimeSpan : TimeSpan.FromMinutes(minutes);
    }

    return TimeSpan.FromHours(12);
}
TimeSpan CloneReadyTimeout()
{
    var raw = app.Configuration["POSTGRES_CLONE_READY_TIMEOUT_MINUTES"];
    if (int.TryParse(raw, out var minutes) && minutes > 0)
    {
        return TimeSpan.FromMinutes(minutes);
    }

    return TimeSpan.FromHours(2);
}

if (string.IsNullOrWhiteSpace(agentKey))
{
    throw new InvalidOperationException("AGENT_KEY must be configured for Docker Agent.");
}

if (app.Environment.IsProduction() && allowAnyContainer)
{
    throw new InvalidOperationException("DOCKER_ALLOW_ANY_CONTAINER=true is not allowed in Production.");
}

if (app.Environment.IsProduction() &&
    !Regex.IsMatch(app.Configuration["DUNCKOPS_VERSION"] ?? "", @"\A[0-9]+\.[0-9]+\.[0-9]+\z"))
{
    throw new InvalidOperationException("Production requires DUNCKOPS_VERSION pinned to a published X.Y.Z release, never latest.");
}

// Middleware de Autenticação via Agent Key
app.Use(async (context, next) =>
{
    if (!context.Request.Headers.TryGetValue("X-Agent-Key", out var providedKey) || !FixedTimeEquals(agentKey, providedKey.ToString()))
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        if (HttpMethods.IsPost(context.Request.Method) && context.Request.Path.StartsWithSegments("/api/engine-operations"))
            Console.WriteLine($"[agent-http] {context.Request.Method} {context.Request.Path} status=401");
        await context.Response.WriteAsync("Unauthorized Agent Key");
        return;
    }

    await next();
    if (HttpMethods.IsPost(context.Request.Method) && context.Request.Path.StartsWithSegments("/api/engine-operations"))
        Console.WriteLine($"[agent-http] {context.Request.Method} {context.Request.Path} status={context.Response.StatusCode}");
});

app.MapGet("/health", () => Results.Ok(new { status = "healthy", service = "docker-agent" }));
// Maintenance fencing spans ALL ordinary requests, including reads that can dispatch native exec helpers.
app.Use(async (context, next) =>
{
    if (context.Request.Path == "/health" || context.Request.Path == "/api/agent-identity/challenge" || context.Request.Path.StartsWithSegments("/api/agent-maintenance"))
    { await next(); return; }
    var gate = context.RequestServices.GetRequiredService<AgentMaintenanceGate>();
    if (!await gate.EnterAsync(context)) return;
    try { await next(); } finally { await gate.ExitAsync(); }
});
app.MapPost("/api/agent-maintenance/{action}", (string action, AgentMaintenanceGate.Request request, AgentMaintenanceGate gate, CancellationToken ct) =>
    gate.ExecuteAsync(action, request, ct)).WithMetadata(new RequestSizeLimitAttribute(4096));
// The existing agent-key middleware authenticates this protocol endpoint. Disabled by default.
app.MapPost("/api/agent-identity/challenge", (AgentIdentityChallenge.Request request, IConfiguration configuration, HttpContext context) =>
    AgentIdentityChallenge.Respond(request, configuration, context)).WithMetadata(new RequestSizeLimitAttribute(4096));
app.MapGet("/api/physical-snapshots/{companyId:guid}/{snapshotId:guid}/absence",
    (Guid companyId, Guid snapshotId, PhysicalSnapshots snapshots, CancellationToken ct) => snapshots.CheckAbsenceAsync(companyId, snapshotId, ct));
app.MapGet("/api/engine-operations/mongodb/snapshots/{companyId:guid}/{snapshotId:guid}/absence",
    (Guid companyId, Guid snapshotId, MongoOperations mongo, CancellationToken ct) => mongo.CheckSnapshotAbsenceAsync(companyId, snapshotId, ct));
app.MapGet("/api/engine-operations/cassandra/restore-admission",
    (CassandraOperations cassandra, CancellationToken ct) => cassandra.CheckRestoreAdmissionAsync(ct));
app.MapPost("/api/physical-snapshots", (HttpRequest request, PhysicalSnapshots snapshots, CancellationToken cancellationToken) =>
    snapshots.ExecuteAsync(request, cancellationToken));
app.MapPost("/api/engine-operations/{engine}/{operation}", (string engine, string operation, HttpRequest request,
    MySqlOperations mysql, MongoOperations mongo, CassandraOperations cassandra, CancellationToken ct) =>
{
    return engine switch
    {
        "mysql" or "mariadb" when operation is "verify-restore" or "restore" or "start-log-collection" or "stop-log-collection" or "restore-pitr" or "configure-standby" or "promote-standby" or "collection-status" or "restore-into"
            => mysql.ExecuteAsync(engine, operation, request, ct),
        "mongodb" when operation is "snapshot" or "start-log-collection" or "stop-log-collection" or "verify-restore" or "restore-pitr" or "configure-standby" or "restore-into" or "collection-status"
            => mongo.ExecuteAsync(operation, request, ct),
        "cassandra" when operation is "snapshot" or "start-log-collection" or "stop-log-collection" or "verify-restore" or "restore-pitr" or "collection-status" or "restore-into"
            => cassandra.ExecuteAsync(operation, request, ct),
        _ => Task.FromResult<IResult>(Results.Json(new { code = "engine_operation.invalid_operation" }, statusCode: 400))
    };
});

app.MapGet("/api/engine-registration/host",
    (EngineRegistration registration, HttpRequest request, CancellationToken ct) =>
        registration.GetHostAsync(request, ct));

app.MapGet("/api/engine-registration/presence",
    (EngineRegistration registration, HttpRequest request, Guid companyId, string containerId, CancellationToken ct) =>
        registration.GetContainerPresenceAsync(request, companyId, containerId, ct));

app.MapGet("/api/engine-registration/inspect",
    (EngineRegistration registration, HttpRequest request, Guid companyId,
        string containerId, string engine, string scope, string? databaseName, string? purpose,
        CancellationToken ct) =>
        registration.InspectAsync(request, companyId, containerId, engine, scope, databaseName, ct, purpose ?? "source"));

app.MapPost("/api/engine-artifacts/{operation}",
    (string operation, HttpRequest request, EngineArtifacts artifacts, CancellationToken ct) =>
        artifacts.ExecuteAsync(operation, request, ct));

app.MapPost("/api/logical-backups/dump", ([FromBody] LogicalBackups.DumpRequest request, LogicalBackups backups, CancellationToken ct) =>
    backups.DumpAsync(request, ct));
app.MapPost("/api/logical-backups/verify", ([FromBody] LogicalBackups.VerifyRequest request, LogicalBackups backups, CancellationToken ct) =>
    backups.VerifyAsync(request, ct));
app.MapPost("/api/logical-backups/restore-into", ([FromBody] LogicalBackups.RestoreRequest request, LogicalBackups backups, CancellationToken ct) =>
    backups.RestoreIntoAsync(request, ct));

EngineProvisioning.MapCleanup(app);
EngineProvisioning.MapPublicAccess(app);
EngineProvisioning.MapRemotePostgres(app);
app.MapPost("/api/engine-instances/create", async ([FromBody] CreateEngineInstanceRequest request, IDockerClient client, CancellationToken cancellationToken) =>
{
    return await EngineProvisioning.CreateAsync(request, client, app.Configuration, cancellationToken);
});

app.MapGet("/api/backup-runtime/status", async (IDockerClient client, CancellationToken cancellationToken) =>
{
    try
    {
        await client.Images.InspectImageAsync(backupRuntimeImage, cancellationToken);
        return Results.Ok(new BackupRuntimeStatusResponse(true, backupRuntimeImage, "Runtime de backup pronto."));
    }
    catch (DockerImageNotFoundException)
    {
        var localMajors = await GetLocalPostgresMajorsAsync(client, postgresRuntimeImagePrefix, cancellationToken);
        if (localMajors.Count > 0)
        {
            var localRuntimeImage = BuildPostgresImageTag(localMajors.Max().ToString(), postgresRuntimeImagePrefix);
            return Results.Ok(new BackupRuntimeStatusResponse(true, localRuntimeImage, "Runtime de backup PostgreSQL pronto."));
        }

        return Results.Ok(new BackupRuntimeStatusResponse(false, backupRuntimeImage, "Imagem de runtime de backup não encontrada."));
    }
    catch (Exception ex)
    {
        return Results.Problem($"Não foi possível verificar a imagem de runtime de backup. {ex.Message}");
    }
});

app.MapGet("/api/postgres/versions", async (IDockerClient client, IHttpClientFactory httpClientFactory, CancellationToken cancellationToken) =>
{
    var localMajors = await GetLocalPostgresMajorsAsync(client, postgresRuntimeImagePrefix, cancellationToken);
    var availableMajors = new HashSet<int>(localMajors);

    try
    {
        foreach (var major in await GetOfficialPostgresMajorsAsync(httpClientFactory, cancellationToken))
        {
            availableMajors.Add(major);
        }
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
    {
        Console.WriteLine($"[WARN] Não foi possível consultar as versões oficiais do PostgreSQL. Usando somente imagens locais. {ex.Message}");
    }

    var orderedMajors = availableMajors.OrderByDescending(major => major).ToArray();
    return Results.Ok(orderedMajors.Select((major, index) => new PostgresRuntimeVersionResponse(
        major,
        index == 0,
        localMajors.Contains(major))));
});

app.MapGet("/api/containers", async ([FromQuery] bool? all, IDockerClient client) =>
{
    try
    {
        var containers = await client.Containers.ListContainersAsync(new ContainersListParameters { All = true });
        var managed = containers.Where(c => 
            allowAnyContainer ||
            (all == true) ||
            (c.Labels != null && c.Labels.TryGetValue("pitr.managed", out var val) && val == "true") ||
            (c.Names?.Any(n => n.StartsWith("/db-pitr-") || n.StartsWith("db-pitr-") || n.StartsWith("/dbpitr-") || n.StartsWith("dbpitr-")) == true)
        ).Select(c => new
        {
            Id = c.ID,
            Name = c.Names?.FirstOrDefault()?.TrimStart('/') ?? c.ID[..Math.Min(c.ID.Length, 12)],
            Image = c.Image,
            Ports = string.Join(", ", (c.Ports ?? []).Select(p => p.PublicPort > 0 ? $"{p.IP}:{p.PublicPort}->{p.PrivatePort}/{p.Type}" : $"{p.PrivatePort}/{p.Type}")),
            IpAddress = c.NetworkSettings?.Networks?.Values.FirstOrDefault()?.IPAddress,
            Labels = c.Labels,
            State = c.State
        });
        return Results.Ok(managed);
    }
    catch (Exception ex)
    {
        return Results.Problem(ex.Message);
    }
});

app.MapGet("/api/containers/{containerName}/published-endpoint", async (string containerName, [FromQuery] int internalPort, IDockerClient client, CancellationToken cancellationToken) =>
{
    if (internalPort is < 1 or > 65535) return Results.BadRequest();
    var realName = await ResolveContainerRealNameAsync(client, containerName);
    if (!await IsManagedContainer(client, realName)) return Results.StatusCode(StatusCodes.Status403Forbidden);
    try
    {
        var inspect = await client.Containers.InspectContainerAsync(realName, cancellationToken);
        var bindings = inspect.NetworkSettings?.Ports;
        if (bindings != null && bindings.TryGetValue($"{internalPort}/tcp", out var list) && list is { Count: > 0 } &&
            int.TryParse(list[0].HostPort, out var port) && port is >= 1 and <= 65535 &&
            !string.IsNullOrWhiteSpace(list[0].HostIP))
        {
            return Results.Ok(new { bindAddress = list[0].HostIP, port });
        }
        return Results.NoContent();
    }
    catch (DockerContainerNotFoundException)
    {
        return Results.NotFound();
    }
    catch (Exception)
    {
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }
});

app.MapGet("/api/containers/{containerId}/env", async (string containerId, IDockerClient client) =>
{
    try
    {
        var inspect = await client.Containers.InspectContainerAsync(containerId);
        
        var envDict = new Dictionary<string, string>();
        if (inspect.Config?.Env != null)
        {
            foreach (var envVar in inspect.Config.Env)
            {
                var parts = envVar.Split('=', 2);
                if (parts.Length == 2)
                {
                    envDict[parts[0]] = parts[1];
                }
                else if (parts.Length == 1)
                {
                    envDict[parts[0]] = string.Empty;
                }
            }
        }
        return Results.Ok(envDict);
    }
    catch (DockerContainerNotFoundException)
    {
        return Results.NotFound(new { message = "Container não encontrado" });
    }
    catch (Exception ex)
    {
        return Results.Problem(ex.Message);
    }
});

app.MapPost("/api/postgres-imports/preflight", async ([FromBody] PostgresImportConnection source, IDockerClient client, IHttpClientFactory httpClientFactory, CancellationToken cancellationToken) =>
{
    if (!IsValidPostgresImportConnection(source))
    {
        return Results.BadRequest("Host, port, database, username and password are required.");
    }

    var effectiveNetwork = await ResolveEffectiveDockerNetworkAsync(client, backupRuntimeNetwork, cancellationToken);
    source = await ResolveManagedPostgresSourceAsync(client, source, effectiveNetwork, cancellationToken);

    // psql is protocol-compatible across supported server majors and discovers the exact
    // pg_dump image before any destination container is created.
    var probe = await RunPostgresClientCommandAsync(
        client,
        17,
        source,
        "psql -v ON_ERROR_STOP=1 -tA -F '|' -c \"SELECT current_setting('server_version_num'), current_setting('server_version'), pg_encoding_to_char(encoding), COALESCE((SELECT string_agg(extname, ',' ORDER BY extname) FROM pg_extension), '') FROM pg_database WHERE datname = current_database()\"",
        effectiveNetwork,
        cancellationToken);
    if (probe.ExitCode != 0)
    {
        return PostgresImportProblem("source_probe", ClassifyPostgresSourceFailure(probe.Output), probe.Output, source);
    }

    var fields = probe.Output.Trim().Split('|');
    if (fields.Length != 4 || !TryResolveServerMajor(fields[0], out var serverMajor, out var requiresVersionUpgrade))
    {
        return Results.Problem("A origem PostgreSQL retornou uma versão de servidor inválida.", statusCode: StatusCodes.Status400BadRequest);
    }

    if (IsPostgresPreRelease(fields[1]))
    {
        return Results.Problem("A origem PostgreSQL usa uma versão de pré-lançamento. Imports automáticos aceitam apenas versões estáveis.", statusCode: StatusCodes.Status400BadRequest);
    }

    var latestStableMajor = serverMajor;
    try
    {
        latestStableMajor = await ResolveLatestPostgresMajorAsync(client, httpClientFactory, postgresRuntimeImagePrefix, cancellationToken);
    }
    catch
    {
        if (requiresVersionUpgrade)
        {
            latestStableMajor = 17;
        }
    }

    var recommendedTargetMajor = requiresVersionUpgrade
        ? Math.Max(10, latestStableMajor)
        : Math.Max(serverMajor, latestStableMajor);
    var dumpClientMajor = requiresVersionUpgrade ? recommendedTargetMajor : serverMajor;

    var dumpProbe = await RunPostgresClientCommandAsync(
        client,
        dumpClientMajor,
        source,
        "pg_dump --schema-only --no-owner --no-acl --no-tablespaces --file=/dev/null",
        effectiveNetwork,
        cancellationToken);
    if (dumpProbe.ExitCode != 0)
    {
        return PostgresImportProblem("source_schema_export", ClassifyPostgresSourceFailure(dumpProbe.Output), dumpProbe.Output, source);
    }

    var extensions = fields[3]
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
        .ToArray();
    return Results.Ok(new PostgresImportPreflightResponse(
        serverMajor,
        fields[1],
        fields[2],
        extensions,
        requiresVersionUpgrade,
        recommendedTargetMajor));
});

app.MapPost("/api/postgres-imports/execute", async ([FromBody] DockerPostgresImportRequest request, IDockerClient client, CancellationToken cancellationToken) =>
{
    if (!IsValidPostgresImportConnection(request.Source) || !IsValidPostgresImportConnection(request.Target) || request.ServerMajor < 10)
    {
        return Results.BadRequest("Parâmetros de importação PostgreSQL inválidos.");
    }

    var effectiveNetwork = await ResolveEffectiveDockerNetworkAsync(client, backupRuntimeNetwork, cancellationToken);
    request = request with
    {
        Source = await ResolveManagedPostgresSourceAsync(client, request.Source, effectiveNetwork, cancellationToken),
        Target = await ResolvePostgresImportTargetAsync(client, request, effectiveNetwork, cancellationToken)
    };

    // Prove the route to the destination before exporting anything from the source.
    var targetProbe = await RunPostgresClientCommandAsync(
        client,
        request.ServerMajor,
        request.Target,
        "for i in 1 2 3; do psql -v ON_ERROR_STOP=1 -tAc 'SELECT 1' && exit 0; sleep 2; done; exit 1",
        effectiveNetwork,
        cancellationToken);
    if (targetProbe.ExitCode != 0)
    {
        return PostgresImportProblem("target_probe", "postgres.import_target_unreachable", targetProbe.Output, request.Source, request.Target);
    }

    var requiredExtensions = request.RequiredExtensions
        .Where(extension => !string.Equals(extension, "plpgsql", StringComparison.OrdinalIgnoreCase))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();
    if (requiredExtensions.Length > 0)
    {
        var extensionValues = string.Join(", ", requiredExtensions.Select(extension => $"({PgQuoteLiteral(extension)})"));
        var extensionCheck = await RunPostgresClientCommandAsync(
            client,
            request.ServerMajor,
            request.Target,
            $"psql -v ON_ERROR_STOP=1 -tA -c {ShellQuote($"WITH required(name) AS (VALUES {extensionValues}) SELECT string_agg(required.name, ',') FROM required LEFT JOIN pg_available_extensions available ON available.name = required.name WHERE available.name IS NULL")}",
            effectiveNetwork,
            cancellationToken);
        if (extensionCheck.ExitCode != 0)
        {
            return Results.Problem($"Não foi possível validar as extensões no destino. {extensionCheck.Output.Trim()}", statusCode: StatusCodes.Status500InternalServerError);
        }

        if (!string.IsNullOrWhiteSpace(extensionCheck.Output))
        {
            return PostgresImportProblem("extensions", "postgres.import_extensions_unavailable", extensionCheck.Output, request.Source, request.Target);
        }
    }

    var importResult = await RunPostgresImportCommandAsync(client, request, effectiveNetwork, cancellationToken);
    if (importResult.ExitCode != 0)
    {
        // RunPostgresImportCommandAsync exits with 81 when the export fails and 82 when the load fails.
        return PostgresImportProblem("copy",
            importResult.ExitCode == 81 ? ClassifyPostgresSourceFailure(importResult.Output) : "postgres.import_restore_failed",
            importResult.Output, request.Source, request.Target);
    }

    var validation = await RunPostgresClientCommandAsync(client, request.ServerMajor, request.Target, "psql -v ON_ERROR_STOP=1 -tAc 'SELECT 1'", effectiveNetwork, cancellationToken);
    if (validation.ExitCode != 0 || validation.Output.Trim() != "1")
    {
        return PostgresImportProblem("validation", "postgres.import_validation_failed", validation.Output, request.Source, request.Target);
    }

    const string countTablesQuery = "psql -v ON_ERROR_STOP=1 -tAc \"SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg_toast%' AND c.relkind IN ('r', 'p')\"";
    var sourceTableCountResult = await RunPostgresClientCommandAsync(client, request.ServerMajor, request.Source, countTablesQuery, effectiveNetwork, cancellationToken);
    var targetTableCountResult = await RunPostgresClientCommandAsync(client, request.ServerMajor, request.Target, countTablesQuery, effectiveNetwork, cancellationToken);
    if (sourceTableCountResult.ExitCode != 0 ||
        targetTableCountResult.ExitCode != 0 ||
        !long.TryParse(sourceTableCountResult.Output.Trim(), out var sourceTables) ||
        !long.TryParse(targetTableCountResult.Output.Trim(), out var targetTables) ||
        sourceTables != targetTables)
    {
        return PostgresImportProblem("table_count", "postgres.import_validation_failed",
            $"source={sourceTableCountResult.Output.Trim()} target={targetTableCountResult.Output.Trim()}", request.Source, request.Target);
    }

    return Results.Ok();
});

app.MapPost("/api/backup-runtime/run", async ([FromBody] BackupRuntimeRunRequest request, IDockerClient client, CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(request.Command))
    {
        return Results.BadRequest("Command is required.");
    }

    var containerName = $"db-pitr-backup-runtime-{Guid.NewGuid():N}";
    var env = request.Environment
        .Where(item => !string.IsNullOrWhiteSpace(item.Key))
        .Select(item => $"{item.Key}={item.Value}")
        .ToList();
    request.Environment.TryGetValue("PITR_SOURCE_CONTAINER", out var sourceContainerName);

    try
    {
        await client.Volumes.CreateAsync(new VolumesCreateParameters
        {
            Name = localBackupVolume,
            Labels = new Dictionary<string, string>
            {
                ["pitr.managed"] = "true",
                ["pitr.role"] = "local-backups"
            }
        }, cancellationToken);
    }
    catch
    {
        // Ignora se já existir
    }

    string effectiveRuntimeImage;
    try
    {
        effectiveRuntimeImage = await ResolvePostgresBackupRuntimeImageAsync(
            client,
            app.Configuration,
            backupRuntimeImage,
            postgresRuntimeImagePrefix,
            request.Environment,
            sourceContainerName,
            cancellationToken);
    }
    catch (Exception ex) when (ex is DockerImageNotFoundException or InvalidOperationException)
    {
        return Results.Problem(
            $"Imagem de runtime de backup '{backupRuntimeImage}' não encontrada e não pôde ser preparada automaticamente. {ex.Message}",
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    try
    {
        var effectiveNetwork = await ResolveEffectiveDockerNetworkAsync(client, backupRuntimeNetwork, cancellationToken);
        var hostConfig = new HostConfig
        {
            AutoRemove = false,
            NetworkMode = string.IsNullOrWhiteSpace(effectiveNetwork) ? null : effectiveNetwork,
            ExtraHosts = new List<string> { "host.docker.internal:host-gateway" },
            Mounts = new List<Mount>
            {
                new()
                {
                    Type = "volume",
                    Source = localBackupVolume,
                    Target = "/backups"
                }
            }
        };

        if (!string.IsNullOrWhiteSpace(sourceContainerName))
        {
            if (!await IsManagedContainer(client, sourceContainerName))
            {
                return Results.Problem(
                    $"Container de origem '{sourceContainerName}' não está autorizado para montagem no runtime de backup.",
                    statusCode: StatusCodes.Status403Forbidden);
            }

            hostConfig.VolumesFrom = new List<string> { $"{sourceContainerName}:ro" };
        }

        var create = await client.Containers.CreateContainerAsync(new CreateContainerParameters
        {
            Image = effectiveRuntimeImage,
            Name = containerName,
            Env = env,
            Entrypoint = new[] { "/bin/sh", "-lc" },
            Cmd = new[] { request.Command },
            Labels = new Dictionary<string, string>
            {
                ["pitr.managed"] = "true",
                ["pitr.role"] = "backup-runtime"
            },
            HostConfig = hostConfig
        }, cancellationToken);

        await client.Containers.StartContainerAsync(create.ID, new ContainerStartParameters(), cancellationToken);
        
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var runtimeTimeout = BackupRuntimeTimeout();
        if (runtimeTimeout != Timeout.InfiniteTimeSpan)
        {
            timeoutCts.CancelAfter(runtimeTimeout);
        }
        
        ContainerWaitResponse wait;
        try
        {
            wait = await client.Containers.WaitContainerAsync(create.ID, timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            await client.Containers.StopContainerAsync(create.ID, new ContainerStopParameters(), CancellationToken.None);
            var timeoutLogs = await client.Containers.GetContainerLogsAsync(
                create.ID, false, new ContainerLogsParameters { ShowStdout = true, ShowStderr = true }, CancellationToken.None);
            var (timeoutStdout, timeoutStderr) = await timeoutLogs.ReadOutputToEndAsync(CancellationToken.None);
            await client.Containers.RemoveContainerAsync(create.ID, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, CancellationToken.None);
            var timeoutLabel = runtimeTimeout == Timeout.InfiniteTimeSpan ? "o limite configurado" : runtimeTimeout.ToString();
            return Results.Problem($"Backup runtime container timed out after {timeoutLabel}. Logs: stdout={timeoutStdout.Trim()}, stderr={timeoutStderr.Trim()}", statusCode: StatusCodes.Status504GatewayTimeout);
        }

        var logs = await client.Containers.GetContainerLogsAsync(
            create.ID,
            false,
            new ContainerLogsParameters
            {
                ShowStdout = true,
                ShowStderr = true,
                Timestamps = false
            },
            cancellationToken);

        var (stdout, stderr) = await logs.ReadOutputToEndAsync(cancellationToken);

        await client.Containers.RemoveContainerAsync(create.ID, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, CancellationToken.None);

        return Results.Ok(new BackupRuntimeRunResponse((int)wait.StatusCode, stdout.Trim(), stderr.Trim()));
    }
    catch (Exception ex)
    {
        try
        {
            await client.Containers.RemoveContainerAsync(containerName, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, CancellationToken.None);
        }
        catch
        {
            // Best effort cleanup only.
        }

        return Results.Problem(ex.Message);
    }
});

// WAL Archive endpoint - copies WAL from source container and archives to storage
app.MapPost("/api/wal/archive", async ([FromBody] WalArchiveRequest request, IDockerClient client, CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(request.SourceContainer) || string.IsNullOrWhiteSpace(request.WalFile))
    {
        return Results.BadRequest("SourceContainer and WalFile are required.");
    }

    if (!await IsManagedContainer(client, request.SourceContainer))
    {
        return Results.Problem(
            $"Container '{request.SourceContainer}' não está autorizado.",
            statusCode: StatusCodes.Status403Forbidden);
    }

    var walArchiveVolume = "db-pitr-wal-archive";
    try
    {
        await client.Volumes.CreateAsync(new VolumesCreateParameters
        {
            Name = walArchiveVolume,
            Labels = new Dictionary<string, string>
            {
                ["pitr.managed"] = "true",
                ["pitr.role"] = "wal-archive"
            }
        }, cancellationToken);
    }
    catch { }

    var walBasename = Path.GetFileName(request.WalFile);
    var tempContainer = $"db-pitr-wal-copy-{Guid.NewGuid():N}";

    try
    {
        var effectiveRuntimeImage = await ResolvePostgresBackupRuntimeImageAsync(
            client,
            app.Configuration,
            backupRuntimeImage,
            postgresRuntimeImagePrefix,
            request.Environment,
            request.SourceContainer,
            cancellationToken);
        var effectiveNetwork = await ResolveEffectiveDockerNetworkAsync(client, backupRuntimeNetwork, cancellationToken);

        // Create a temporary container to copy WAL file from source
        var copyConfig = new CreateContainerParameters
        {
            Image = effectiveRuntimeImage,
            Name = tempContainer,
            Entrypoint = new[] { "/bin/sh", "-lc" },
            Cmd = new[] { $"cp {request.WalFile} /wal/{walBasename}" },
            HostConfig = new HostConfig
            {
                AutoRemove = false,
                VolumesFrom = new List<string> { $"{request.SourceContainer}:ro" },
                Mounts = new List<Mount>
                {
                    new() { Type = "volume", Source = walArchiveVolume, Target = "/wal" }
                }
            }
        };

        var copyContainer = await client.Containers.CreateContainerAsync(copyConfig, cancellationToken);
        await client.Containers.StartContainerAsync(copyContainer.ID, new ContainerStartParameters(), cancellationToken);
        
        // Wait for copy to complete (container exits when done)
        var copyWaitTimeout = TimeSpan.FromSeconds(30);
        var copyStartTime = DateTime.UtcNow;
        Docker.DotNet.Models.ContainerInspectResponse? copyInspect = null;
        
        while (DateTime.UtcNow - copyStartTime < copyWaitTimeout)
        {
            copyInspect = await client.Containers.InspectContainerAsync(copyContainer.ID, cancellationToken);
            if (copyInspect.State.Status == "exited")
                break;
            await Task.Delay(100, cancellationToken);
        }
        
        if (copyInspect == null || copyInspect.State.Status != "exited")
        {
            // Timeout - stop and remove container
            await client.Containers.StopContainerAsync(copyContainer.ID, new ContainerStopParameters(), CancellationToken.None);
            await client.Containers.RemoveContainerAsync(copyContainer.ID, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, CancellationToken.None);
            return Results.Problem("WAL file copy timed out.", statusCode: StatusCodes.Status504GatewayTimeout);
        }
        
        // Check exit code
        if (copyInspect.State.ExitCode != 0)
        {
            // Get logs for debugging
            var copyLogs = await client.Containers.GetContainerLogsAsync(copyContainer.ID, false, new ContainerLogsParameters { ShowStdout = true, ShowStderr = true }, CancellationToken.None);
            var (copyStdout, copyStderr) = await copyLogs.ReadOutputToEndAsync(CancellationToken.None);
            
            await client.Containers.RemoveContainerAsync(copyContainer.ID, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, CancellationToken.None);
            return Results.Problem($"WAL file copy failed with exit code {copyInspect.State.ExitCode}: stdout={copyStdout.Trim()}, stderr={copyStderr.Trim()}", statusCode: StatusCodes.Status500InternalServerError);
        }
        
        await client.Containers.RemoveContainerAsync(copyContainer.ID, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, CancellationToken.None);

        // Now run wal-g in backup-runtime with the WAL file
        var containerName = $"db-pitr-backup-runtime-{Guid.NewGuid():N}";
        var env = request.Environment
            .Where(item => !string.IsNullOrWhiteSpace(item.Key))
            .Select(item => $"{item.Key}={item.Value}")
            .ToList();

        var hostConfig = new HostConfig
        {
            AutoRemove = false,
            NetworkMode = string.IsNullOrWhiteSpace(effectiveNetwork) ? null : effectiveNetwork,
            ExtraHosts = new List<string> { "host.docker.internal:host-gateway" },
            Mounts = new List<Mount>
            {
                new() { Type = "volume", Source = walArchiveVolume, Target = "/wal" },
                new() { Type = "volume", Source = localBackupVolume, Target = "/backups" }
            }
        };

        var create = await client.Containers.CreateContainerAsync(new CreateContainerParameters
        {
            Image = effectiveRuntimeImage,
            Name = containerName,
            Env = env,
            Entrypoint = new[] { "/bin/sh", "-lc" },
            Cmd = new[] { $"/usr/local/bin/wal-g wal-push /wal/{walBasename}" },
            Labels = new Dictionary<string, string>
            {
                ["pitr.managed"] = "true",
                ["pitr.role"] = "backup-runtime"
            },
            HostConfig = hostConfig
        }, cancellationToken);

        await client.Containers.StartContainerAsync(create.ID, new ContainerStartParameters(), cancellationToken);
        
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromMinutes(2));
        
        ContainerWaitResponse wait;
        try
        {
            wait = await client.Containers.WaitContainerAsync(create.ID, timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            await client.Containers.StopContainerAsync(create.ID, new ContainerStopParameters(), CancellationToken.None);
            await client.Containers.RemoveContainerAsync(create.ID, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, CancellationToken.None);
            return Results.Problem("WAL archive timed out", statusCode: StatusCodes.Status504GatewayTimeout);
        }

        var logs = await client.Containers.GetContainerLogsAsync(
            create.ID, false, new ContainerLogsParameters { ShowStdout = true, ShowStderr = true }, cancellationToken);
        var (stdout, stderr) = await logs.ReadOutputToEndAsync(cancellationToken);

        await client.Containers.RemoveContainerAsync(create.ID, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, CancellationToken.None);

        return Results.Ok(new BackupRuntimeRunResponse((int)wait.StatusCode, stdout.Trim(), stderr.Trim()));
    }
    catch (Exception ex)
    {
        try { await client.Containers.RemoveContainerAsync(tempContainer, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, CancellationToken.None); } catch { }
        return Results.Problem(ex.Message);
    }
});

app.MapGet("/api/system/metrics", async () =>
{
    try
    {
        // CPU
        double cpuUsage = 0;
        try
        {
            var stat1 = await File.ReadAllLinesAsync("/proc/stat");
            await Task.Delay(500);
            var stat2 = await File.ReadAllLinesAsync("/proc/stat");

            var cpu1 = stat1.FirstOrDefault(l => l.StartsWith("cpu "))?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var cpu2 = stat2.FirstOrDefault(l => l.StartsWith("cpu "))?.Split(' ', StringSplitOptions.RemoveEmptyEntries);

            if (cpu1 != null && cpu2 != null && cpu1.Length >= 5 && cpu2.Length >= 5)
            {
                var idle1 = long.Parse(cpu1[4]);
                var total1 = cpu1.Skip(1).Take(7).Select(long.Parse).Sum();
                
                var idle2 = long.Parse(cpu2[4]);
                var total2 = cpu2.Skip(1).Take(7).Select(long.Parse).Sum();

                var idleDelta = idle2 - idle1;
                var totalDelta = total2 - total1;

                if (totalDelta > 0)
                {
                    cpuUsage = 100.0 * (totalDelta - idleDelta) / totalDelta;
                }
            }
        }
        catch { }

        // Memory
        long memTotal = 0, memFree = 0, memAvailable = 0;
        try
        {
            var meminfo = await File.ReadAllLinesAsync("/proc/meminfo");
            foreach (var line in meminfo)
            {
                if (line.StartsWith("MemTotal:")) memTotal = long.Parse(Regex.Match(line, @"\d+").Value) * 1024;
                if (line.StartsWith("MemFree:")) memFree = long.Parse(Regex.Match(line, @"\d+").Value) * 1024;
                if (line.StartsWith("MemAvailable:")) memAvailable = long.Parse(Regex.Match(line, @"\d+").Value) * 1024;
            }
        }
        catch { }

        var memoryUsed = memTotal - (memAvailable > 0 ? memAvailable : memFree);

        // Disk
        long diskTotal = 0, diskUsed = 0, diskFree = 0;
        try
        {
            var drive = DriveInfo.GetDrives().FirstOrDefault(d => d.IsReady && d.Name == "/");
            if (drive != null)
            {
                diskTotal = drive.TotalSize;
                diskFree = drive.AvailableFreeSpace;
                diskUsed = diskTotal - diskFree;
            }
        }
        catch { }

        return Results.Ok(new
        {
            CpuUsage = cpuUsage,
            MemoryTotal = memTotal,
            MemoryUsed = memoryUsed,
            MemoryFree = memTotal - memoryUsed,
            DiskTotal = diskTotal,
            DiskUsed = diskUsed,
            DiskFree = diskFree,
            CollectedAt = DateTime.UtcNow
        });
    }
    catch (Exception ex)
    {
        return Results.Problem(ex.Message);
    }
});

app.MapPost("/api/system/update", (SystemUpdates.Request request, SystemUpdates updates, CancellationToken ct) =>
    updates.StartAsync(request, ct));
app.MapPost("/api/system/rollback", (SystemUpdates.RollbackRequest request, SystemUpdates updates, CancellationToken ct) =>
    updates.StartRollbackAsync(request, ct));
app.MapGet("/api/system/rollback-target", async (SystemUpdates updates, CancellationToken ct) =>
{
    try
    {
        var version = await updates.GetRollbackTargetAsync(ct);
        return version is null ? Results.NoContent() : Results.Ok(new { version });
    }
    catch (Exception) when (!ct.IsCancellationRequested) { return Results.NoContent(); }
});
app.MapGet("/api/system/update-status", async (SystemUpdates updates, CancellationToken ct) =>
{
    var operation = await updates.GetAsync(ct);
    return operation is null ? Results.NoContent() : Results.Ok(operation);
});

app.MapPost("/api/postgres-clones", async ([FromBody] DockerPostgresCloneRequest request, IDockerClient client, IHttpClientFactory httpClientFactory, CancellationToken cancellationToken) =>
{
    try
    {
        await client.Volumes.CreateAsync(new VolumesCreateParameters
        {
            Name = localBackupVolume,
            Labels = new Dictionary<string, string>
            {
                ["pitr.managed"] = "true",
                ["pitr.role"] = "local-backups"
            }
        }, cancellationToken);
    }
    catch
    {
        // Ignora se já existir
    }

    if (string.IsNullOrWhiteSpace(request.SourceContainer) || string.IsNullOrWhiteSpace(request.CloneName))
    {
        return Results.BadRequest("SourceContainer and CloneName are required.");
    }

    var useCurrentSource = string.Equals(request.SourceMode, "current", StringComparison.OrdinalIgnoreCase);
    var sourceRealName = await ResolveContainerRealNameAsync(client, request.SourceContainer);
    var sourceExists = await ContainerExistsAsync(client, sourceRealName, cancellationToken);

    if (useCurrentSource || sourceExists)
    {
        if (!await IsManagedContainer(client, sourceRealName))
        {
            return Results.Problem(
                $"Container de origem '{sourceRealName}' não está autorizado para branch.",
                statusCode: StatusCodes.Status403Forbidden);
        }
    }

    var requestedDatabaseName = string.IsNullOrWhiteSpace(request.DatabaseName) ? "postgres" : request.DatabaseName.Trim();
    var requestedUsername = string.IsNullOrWhiteSpace(request.Username) ? "postgres" : request.Username.Trim();
    var requestedPassword = string.IsNullOrWhiteSpace(request.Password) ? "postgres" : request.Password;
    var safeName = SanitizeDockerName(request.CloneName);
    var containerName = safeName;
    var volumeName = BuildDockerName("db-pitr-branch", safeName);
    var hostPort = Random.Shared.Next(23000, 23999);
    IList<string>? sourceContainerCommand = null;
    var sourceContainerEnvironment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    if (await ContainerExistsAsync(client, containerName, cancellationToken))
    {
        return Results.Problem(title: "postgres.clone_name_in_use", statusCode: StatusCodes.Status409Conflict);
    }

    string? targetContainerId = null;
    var volumeOwner = Guid.NewGuid().ToString("N");
    try
    {
        // A previous uncertain request may have left a destination volume without
        // a container. Never reuse or overwrite it merely because the name is free.
        var existingVolumes = await client.Volumes.ListAsync(new(), cancellationToken);
        if (existingVolumes.Volumes?.Any(volume => volume.Name == volumeName) == true)
        {
            return Results.Problem("postgres.clone_volume_exists_preserved", statusCode: StatusCodes.Status409Conflict);
        }
        var isClean = string.Equals(request.SourceMode, "clean", StringComparison.OrdinalIgnoreCase);
        var effectiveNetwork = await ResolveEffectiveDockerNetworkAsync(client, backupRuntimeNetwork, cancellationToken);

        var environment = request.Environment ?? new Dictionary<string, string>();
        string postgresImage = string.Empty;
        Console.WriteLine($"[DEBUG] request.SourceMode = {request.SourceMode}");
        Console.WriteLine($"[DEBUG] sourceExists = {sourceExists}");
        Console.WriteLine($"[DEBUG] useCurrentSource = {useCurrentSource}");
        Console.WriteLine($"[DEBUG] Environment variables count = {environment.Count}");
        if (environment.Count > 0)
        {
            foreach (var kv in environment)
            {
                var displayValue = IsSensitiveEnvironmentKey(kv.Key) ? "<redacted>" : kv.Value;
                Console.WriteLine($"[DEBUG] Env: {kv.Key} = {displayValue}");
            }
        }

        if (sourceExists)
        {
            var source = await client.Containers.InspectContainerAsync(sourceRealName, cancellationToken);
            sourceContainerCommand = source.Config?.Cmd;
            sourceContainerEnvironment = ParseEnvironmentVariables(source.Config?.Env);
            if (IsPostgresPreRelease(source.Config?.Image))
            {
                return Results.Problem("A origem PostgreSQL usa uma versão de pré-lançamento. Use uma versão estável ou habilite-a explicitamente após validá-la.", statusCode: StatusCodes.Status400BadRequest);
            }

            var postgresMajor = await ResolvePostgresMajorAsync(client, sourceRealName, source.Config?.Image, environment, cancellationToken);
            if (string.IsNullOrWhiteSpace(postgresMajor))
            {
                return Results.Problem(
                    $"Não foi possível identificar a versão principal do PostgreSQL no container '{sourceRealName}'.",
                    statusCode: StatusCodes.Status500InternalServerError);
            }

            postgresImage = BuildPostgresImageTag(postgresMajor, postgresRuntimeImagePrefix);
            Console.WriteLine($"[DEBUG] Source container exists. Using postgres major {postgresMajor} -> {postgresImage}");
        }
        else
        {
            if (useCurrentSource)
            {
                throw new Exception($"O container de origem '{sourceRealName}' não existe localmente.");
            }

            if (environment.TryGetValue("POSTGRES_VERSION", out var versionStr) && !string.IsNullOrEmpty(versionStr))
            {
                Console.WriteLine($"[DEBUG] Found POSTGRES_VERSION: {versionStr}");
                if (IsPostgresPreRelease(versionStr))
                {
                    return Results.Problem("POSTGRES_VERSION aponta para uma versão de pré-lançamento. Use uma major estável.", statusCode: StatusCodes.Status400BadRequest);
                }

                var postgresMajor = ResolvePostgresMajor(versionStr);
                if (string.IsNullOrWhiteSpace(postgresMajor))
                {
                    return Results.Problem(
                        $"POSTGRES_VERSION inválido: '{versionStr}'. Use uma major estável do PostgreSQL.",
                        statusCode: StatusCodes.Status400BadRequest);
                }

                postgresImage = BuildPostgresImageTag(postgresMajor, postgresRuntimeImagePrefix);
            }
            else
            {
                var defaultMajor = await ResolveLatestPostgresMajorAsync(client, httpClientFactory, postgresRuntimeImagePrefix, cancellationToken);
                postgresImage = BuildPostgresImageTag(defaultMajor.ToString(), postgresRuntimeImagePrefix);
            }
        }

        var requestedPostgresMajor = ResolvePostgresMajor(postgresImage)
            ?? throw new InvalidOperationException("Não foi possível resolver a major PostgreSQL selecionada.");
        var postgresMajorNumber = int.TryParse(requestedPostgresMajor, out var parsedPostgresMajor)
            ? parsedPostgresMajor
            : throw new InvalidOperationException("A major PostgreSQL selecionada é inválida.");
        var postgresVolumeTarget = postgresMajorNumber >= 18 ? "/var/lib/postgresql" : "/var/lib/postgresql/data";
        var restoreDataPath = postgresMajorNumber >= 18
            ? $"/restore-data/{postgresMajorNumber}/docker"
            : "/restore-data";
        try
        {
            await EnsurePostgresRuntimeImageAsync(client, postgresImage, requestedPostgresMajor, cancellationToken);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"PostgreSQL runtime image {postgresImage} failed: {ex.Message}");
            return Results.Problem(title: "postgres.runtime_image_failed", statusCode: StatusCodes.Status500InternalServerError);
        }

        Console.WriteLine($"[DEBUG] Final postgresImage resolved to: {postgresImage}");

        await client.Volumes.CreateAsync(new VolumesCreateParameters
        {
            Name = volumeName,
            Labels = new Dictionary<string, string>
            {
                ["pitr.managed"] = "true",
                ["pitr.role"] = "postgres-branch",
                ["pitr.provision-operation"] = volumeOwner
            }
        }, cancellationToken);

        // useCurrentSource já declarado e atribuído no escopo externo

        var env = environment
            .Where(item => !string.IsNullOrWhiteSpace(item.Key))
            .Select(item => $"{item.Key}={item.Value}")
            .ToList();
        var sourceFilePrefix = TryGetEnvironmentValue(environment, "WALG_FILE_PREFIX");
        // Azure Blob and SFTP destinations use their own WAL-G prefix variable; the clone logic is the same as S3.
        var remotePrefixKey = new[] { "WALG_S3_PREFIX", "WALG_AZ_PREFIX", "WALG_SSH_PREFIX" }
            .FirstOrDefault(key => !string.IsNullOrWhiteSpace(TryGetEnvironmentValue(environment, key))) ?? "WALG_S3_PREFIX";
        var sourceS3Prefix = TryGetEnvironmentValue(environment, remotePrefixKey);
        var cloneFilePrefix = !string.IsNullOrWhiteSpace(sourceFilePrefix)
            ? BuildCloneWalPrefix(sourceFilePrefix, sourceRealName, request.CloneName)
            : null;
        var cloneS3Prefix = !string.IsNullOrWhiteSpace(sourceS3Prefix)
            ? BuildCloneWalPrefix(sourceS3Prefix, sourceRealName, request.CloneName)
            : null;

        var postgresServerEnv = environment
            .Where(item => !string.IsNullOrWhiteSpace(item.Key) && !IsPostgresClientEnvironment(item.Key))
            .Select(item => 
            {
                if (item.Key.Equals("WALG_FILE_PREFIX", StringComparison.OrdinalIgnoreCase))
                {
                    return $"{item.Key}={cloneFilePrefix ?? item.Value}";
                }
                if (item.Key.Equals(remotePrefixKey, StringComparison.OrdinalIgnoreCase))
                {
                    return $"{item.Key}={cloneS3Prefix ?? item.Value}";
                }
                return $"{item.Key}={item.Value}";
            })
            .ToList();

        var restoreLogs = string.Empty;
        var effectiveComputeProfile = ResolveComputeProfile(request.ComputeProfile, sourceContainerCommand);
        if (!useCurrentSource && !isClean)
        {
            var restoreCommand = string.IsNullOrWhiteSpace(request.BackupName) || request.BackupName.Equals("latest", StringComparison.OrdinalIgnoreCase)
                ? $"mkdir -p {restoreDataPath} && /usr/local/bin/wal-g backup-fetch {restoreDataPath} LATEST"
                : $"mkdir -p {restoreDataPath} && /usr/local/bin/wal-g backup-fetch {restoreDataPath} {ShellQuote(request.BackupName)}";
            // Configuration belongs to this newly restored destination volume.
            // Do not inherit another restore target or a streaming source.
            restoreCommand += $" && sed -i -E '/^[[:space:]]*(recovery_target(_time|_lsn|_name|_xid|_timeline|_inclusive|_action)?|primary_conninfo|primary_slot_name)[[:space:]]*=/d' {restoreDataPath}/postgresql.auto.conf {restoreDataPath}/postgresql.conf";
            restoreCommand += $" && rm -f {restoreDataPath}/standby.signal {restoreDataPath}/recovery.signal";
            var walFetchCommand = !string.IsNullOrWhiteSpace(sourceFilePrefix)
                ? $"env {ShellQuote($"WALG_FILE_PREFIX={sourceFilePrefix}")} /usr/local/bin/wal-g wal-fetch %f %p"
                : !string.IsNullOrWhiteSpace(sourceS3Prefix)
                    ? $"env {ShellQuote($"{remotePrefixKey}={sourceS3Prefix}")} /usr/local/bin/wal-g wal-fetch %f %p"
                    : "/usr/local/bin/wal-g wal-fetch %f %p";
            // Quote independently for PostgreSQL configuration and the shell that writes it.
            var restoreConfigLine = "restore_command = '" + walFetchCommand.Replace("\\", "\\\\").Replace("'", "''") + "'";
            restoreCommand += $" && printf '%s\\n' {ShellQuote(restoreConfigLine)} >> {restoreDataPath}/postgresql.auto.conf";
            restoreCommand += request.KeepStandby
                ? $" && echo \"recovery_target_timeline = 'latest'\" >> {restoreDataPath}/postgresql.auto.conf"
                : $" && echo \"recovery_target_timeline = 'current'\" >> {restoreDataPath}/postgresql.auto.conf";
            restoreCommand += $" && sed -i '/^port = /d' {restoreDataPath}/postgresql.conf && sed -i '/^listen_addresses = /d' {restoreDataPath}/postgresql.conf";
            restoreCommand += $" && echo \"port = 5432\" >> {restoreDataPath}/postgresql.conf && echo \"listen_addresses = '*'\" >> {restoreDataPath}/postgresql.conf";
            restoreCommand += $" && echo \"host all all 127.0.0.1/32 trust\" >> {restoreDataPath}/pg_hba.conf && echo \"host all all 0.0.0.0/0 scram-sha-256\" >> {restoreDataPath}/pg_hba.conf";
            if (request.KeepStandby)
            {
                var applyDelay = string.IsNullOrWhiteSpace(request.ApplyDelay) ? "2h" : request.ApplyDelay.Trim();
                restoreCommand += $" && echo \"recovery_min_apply_delay = {ShellQuote(applyDelay)}\" >> {restoreDataPath}/postgresql.auto.conf";
                restoreCommand += $" && echo \"hot_standby = on\" >> {restoreDataPath}/postgresql.auto.conf";
                restoreCommand += $" && echo \"wal_retrieve_retry_interval = '5s'\" >> {restoreDataPath}/postgresql.auto.conf";
            }
            else if (!string.IsNullOrWhiteSpace(request.RecoveryTargetTime))
            {
                var targetTime = request.RecoveryTargetTime;
                if (DateTime.TryParse(targetTime, out var parsedTime))
                {
                    targetTime = parsedTime.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss.ffffff") + " UTC";
                }
                restoreCommand += $" && echo \"recovery_target_time = {ShellQuote(targetTime)}\" >> {restoreDataPath}/postgresql.auto.conf && echo \"recovery_target_action = 'promote'\" >> {restoreDataPath}/postgresql.auto.conf";
            }
            else
            {
                // Full-backup recovery must stop at the first consistent point,
                // not silently replay later archived transactions. A specific
                // base backup is not a time target or a standby configuration.
                restoreCommand += $" && echo \"recovery_target = 'immediate'\" >> {restoreDataPath}/postgresql.auto.conf && echo \"recovery_target_action = 'promote'\" >> {restoreDataPath}/postgresql.auto.conf";
            }

            var initialProfile = NormalizeComputeProfile(effectiveComputeProfile);
            var maxConn = request.KeepStandby ? "100" : (initialProfile == "standard" ? "50" : "20");
            var profileLines = initialProfile switch
            {
                "production" => new[] { "shared_buffers = '128MB'", "max_connections = 100", "work_mem = '4MB'", "maintenance_work_mem = '64MB'", "jit = off" },
                "standard" => new[] { "shared_buffers = '64MB'", $"max_connections = {maxConn}", "work_mem = '2MB'", "maintenance_work_mem = '32MB'", "effective_cache_size = '256MB'", "jit = off" },
                _ => new[] { "shared_buffers = '32MB'", $"max_connections = {maxConn}", "work_mem = '1MB'", "maintenance_work_mem = '16MB'", "effective_cache_size = '128MB'", "jit = off" }
            };
            foreach (var line in profileLines)
            {
                restoreCommand += $" && echo {ShellQuote(line)} >> {restoreDataPath}/postgresql.auto.conf";
            }
            restoreCommand += request.KeepStandby
                ? $" && touch {restoreDataPath}/standby.signal && chown -R 999:999 /restore-data"
                : $" && touch {restoreDataPath}/recovery.signal && chown -R 999:999 /restore-data";

            var restoreContainer = await client.Containers.CreateContainerAsync(new CreateContainerParameters
            {
                Image = postgresImage,
                Name = $"db-pitr-restore-{Guid.NewGuid():N}",
                Env = env,
                Entrypoint = new[] { "/bin/sh", "-lc" },
                Cmd = new[] { restoreCommand },
                HostConfig = new HostConfig
                {
                    AutoRemove = false,
                    NetworkMode = string.IsNullOrWhiteSpace(effectiveNetwork) ? null : effectiveNetwork,
                    ExtraHosts = new List<string> { "host.docker.internal:host-gateway" },
                    Mounts = new List<Mount>
                    {
                        new() { Type = "volume", Source = volumeName, Target = "/restore-data" },
                        new() { Type = "volume", Source = localBackupVolume, Target = "/backups" }
                    }
                },
                Labels = new Dictionary<string, string>
                {
                    ["pitr.managed"] = "true",
                    ["pitr.role"] = "restore-runtime"
                }
            }, cancellationToken);

            await client.Containers.StartContainerAsync(restoreContainer.ID, new ContainerStartParameters(), cancellationToken);
            var wait = await client.Containers.WaitContainerAsync(restoreContainer.ID, cancellationToken);
            var logsStream = await client.Containers.GetContainerLogsAsync(
                restoreContainer.ID,
                false,
                new ContainerLogsParameters { ShowStdout = true, ShowStderr = true },
                cancellationToken);
            var (stdout, stderr) = await logsStream.ReadOutputToEndAsync(cancellationToken);
            restoreLogs = $"{stdout.Trim()}\n{stderr.Trim()}".Trim();
            if (wait.StatusCode != 0)
            {
                return Results.Problem(
                    "postgres.clone_restore_failed_preserved",
                    statusCode: StatusCodes.Status500InternalServerError);
            }
            await client.Containers.RemoveContainerAsync(restoreContainer.ID, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, CancellationToken.None);
        }

        var sourceAdminUserCandidates = BuildCandidateValues(
            "postgres",
            request.Username,
            TryGetEnvironmentValue(sourceContainerEnvironment, "PGUSER"),
            TryGetEnvironmentValue(sourceContainerEnvironment, "POSTGRES_USER"),
            TryGetEnvironmentValue(environment, "PGUSER"),
            TryGetEnvironmentValue(environment, "POSTGRES_USER"));
        var sourceAdminDatabaseCandidates = BuildCandidateValues(
            "postgres",
            request.SourceDatabaseName,
            request.DatabaseName,
            TryGetEnvironmentValue(sourceContainerEnvironment, "PGDATABASE"),
            TryGetEnvironmentValue(sourceContainerEnvironment, "POSTGRES_DB"),
            TryGetEnvironmentValue(environment, "PGDATABASE"),
            TryGetEnvironmentValue(environment, "POSTGRES_DB"),
            "template1");

        effectiveComputeProfile = ResolveComputeProfile(request.ComputeProfile, sourceContainerCommand);
        Console.WriteLine($"[DEBUG] Requested compute profile = '{request.ComputeProfile ?? "<null>"}', effective = '{effectiveComputeProfile}'");
        var postgresCommand = BuildPostgresCommand(effectiveComputeProfile, isClean, !request.DisableArchive, request.KeepStandby);
        var postgresAdminUser = isClean ? requestedUsername : request.KeepStandby
            ? BuildCandidateValues(
                TryGetEnvironmentValue(environment, "PGUSER"),
                TryGetEnvironmentValue(sourceContainerEnvironment, "POSTGRES_USER"),
                TryGetEnvironmentValue(sourceContainerEnvironment, "PGUSER"),
                "postgres")[0]
            : "postgres";
        var postgresAdminDatabase = isClean ? requestedDatabaseName : request.KeepStandby
            ? BuildCandidateValues(
                TryGetEnvironmentValue(environment, "PGDATABASE"),
                TryGetEnvironmentValue(sourceContainerEnvironment, "POSTGRES_DB"),
                TryGetEnvironmentValue(sourceContainerEnvironment, "PGDATABASE"),
                request.SourceDatabaseName,
                "postgres")[0]
            : "postgres";

        var create = await client.Containers.CreateContainerAsync(new CreateContainerParameters
        {
            Image = postgresImage,
            Name = containerName,
            Cmd = postgresCommand,
            Env = postgresServerEnv.Concat(new[] 
            { 
                $"POSTGRES_PASSWORD={requestedPassword}",
                $"POSTGRES_USER={postgresAdminUser}",
                $"POSTGRES_DB={postgresAdminDatabase}"
            }).ToList(),
            ExposedPorts = new Dictionary<string, EmptyStruct> { ["5432/tcp"] = default },
            Healthcheck = new HealthConfig
            {
                Test = new[] { "CMD-SHELL", $"pg_isready -h 127.0.0.1 -p 5432 -U {ShellQuote(postgresAdminUser)} -d {ShellQuote(postgresAdminDatabase)}" },
                Interval = TimeSpan.FromSeconds(5),
                Timeout = TimeSpan.FromSeconds(3),
                Retries = 12,
                StartPeriod = ToDockerDurationNanoseconds(TimeSpan.FromSeconds(5))
            },
            HostConfig = new HostConfig
            {
                NetworkMode = string.IsNullOrWhiteSpace(effectiveNetwork) ? null : effectiveNetwork,
                ExtraHosts = new List<string> { "host.docker.internal:host-gateway" },
                // Managed databases must come back after a host reboot, like the control plane.
                RestartPolicy = new RestartPolicy { Name = RestartPolicyKind.UnlessStopped },
                PortBindings = new Dictionary<string, IList<PortBinding>>
                {
                    ["5432/tcp"] = new List<PortBinding> { new() { HostIP = postgresBindAddress, HostPort = hostPort.ToString() } }
                },
                Mounts = new List<Mount>
                {
                    new() { Type = "volume", Source = volumeName, Target = postgresVolumeTarget },
                    new() { Type = "volume", Source = localBackupVolume, Target = "/backups" }
                }
            },
            Labels = request.CompanyId.HasValue
                ? new Dictionary<string, string>
                {
                    ["pitr.managed"] = "true",
                    ["pitr.role"] = request.KeepStandby ? "postgres-delayed-standby" : "postgres-branch",
                    ["pitr.source"] = sourceRealName,
                    ["pitr.company-id"] = request.CompanyId.Value.ToString("D")
                }
                : new Dictionary<string, string>
                {
                    ["pitr.managed"] = "true",
                    ["pitr.role"] = request.KeepStandby ? "postgres-delayed-standby" : "postgres-branch",
                    ["pitr.source"] = sourceRealName
                }
        }, cancellationToken);

        // recovery_target_time stops at the first commit AFTER the target. When no such commit was archived
        // (idle source), PostgreSQL replays the whole archive and ends with FATAL "recovery ended before
        // configured recovery target was reached". The API only admits targets inside the proven archive
        // coverage (base LSN/timeline + unbroken verified segments up to the target), so every commit up to the
        // target is in the replayed WAL and none after it: replaying to the end of the archive yields exactly the
        // target state. Retry once that way; any other failure keeps the destination preserved.
        var archiveEndRetried = false;
        async Task<bool> RetryAtArchiveEndAsync()
        {
            if (archiveEndRetried || useCurrentSource || isClean || request.KeepStandby || string.IsNullOrWhiteSpace(request.RecoveryTargetTime))
                return false;
            var logs = await ReadContainerLogsAsync(client, create.ID, CancellationToken.None);
            if (!logs.Contains("recovery ended before configured recovery target was reached", StringComparison.OrdinalIgnoreCase))
                return false;
            archiveEndRetried = true;
            Console.WriteLine($"[INFO] {containerName}: no commit after the recovery target in the archive; replaying to the archive end.");
            try { await client.Containers.StopContainerAsync(create.ID, new ContainerStopParameters { WaitBeforeKillSeconds = 30 }, cancellationToken); } catch { }
            var fix = await client.Containers.CreateContainerAsync(new CreateContainerParameters
            {
                Image = postgresImage,
                Name = $"db-pitr-restore-target-{Guid.NewGuid():N}",
                Entrypoint = new[] { "/bin/sh", "-c" },
                Cmd = new[] { $"sed -i -E '/^[[:space:]]*recovery_target_time[[:space:]]*=/d' {restoreDataPath}/postgresql.auto.conf && touch {restoreDataPath}/recovery.signal && chown -R 999:999 /restore-data" },
                HostConfig = new HostConfig
                {
                    AutoRemove = false,
                    NetworkMode = "none",
                    Mounts = new List<Mount> { new() { Type = "volume", Source = volumeName, Target = "/restore-data" } }
                },
                Labels = new Dictionary<string, string> { ["pitr.managed"] = "true", ["pitr.role"] = "restore-runtime" }
            }, cancellationToken);
            await client.Containers.StartContainerAsync(fix.ID, new ContainerStartParameters(), cancellationToken);
            var fixWait = await client.Containers.WaitContainerAsync(fix.ID, cancellationToken);
            await client.Containers.RemoveContainerAsync(fix.ID, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, CancellationToken.None);
            if (fixWait.StatusCode != 0) return false;
            await client.Containers.StartContainerAsync(create.ID, new ContainerStartParameters(), cancellationToken);
            return (await WaitForContainerReadyAsync(client, create.ID, CloneReadyTimeout(), cancellationToken)).Ready;
        }

        targetContainerId = create.ID;
        await client.Containers.StartContainerAsync(create.ID, new ContainerStartParameters(), cancellationToken);
        var readiness = await WaitForContainerReadyAsync(client, create.ID, CloneReadyTimeout(), cancellationToken);
        if (!readiness.Ready && await RetryAtArchiveEndAsync())
            readiness = (true, "healthy");
        if (!readiness.Ready)
        {
            var containerLogs = await ReadContainerLogsAsync(client, create.ID, CancellationToken.None);
            var missingWalMatches = Regex.Matches(containerLogs, @"Archive\s+'([^']+)'\s+does\s+not\s+exist", RegexOptions.IgnoreCase);
            var hasFatalMissingWal = missingWalMatches.Count > 0 && missingWalMatches.Cast<Match>().Any(m => !m.Groups[1].Value.EndsWith(".history", StringComparison.OrdinalIgnoreCase));
            if (hasFatalMissingWal)
            {
                return Results.Problem(
                    "postgres.clone_missing_wal_preserved",
                    statusCode: StatusCodes.Status500InternalServerError);
            }

            return Results.Problem(
                "postgres.clone_not_ready_preserved",
                statusCode: StatusCodes.Status500InternalServerError);
        }

        var actualSourceDatabaseName = !string.IsNullOrWhiteSpace(request.SourceDatabaseName) ? request.SourceDatabaseName.Trim() : "postgres";

        if (!useCurrentSource && !request.KeepStandby)
        {
            if (!isClean)
            {
                // PITR restore: trust auth was added to pg_hba.conf during restore to allow password reset.
                // Phase 1: Wait for PostgreSQL to exit recovery mode using trust auth (no password needed).
                var writable = await WaitForPostgresWritableAsync(
                    client,
                    create.ID,
                    sourceAdminUserCandidates,
                    null,
                    sourceAdminDatabaseCandidates,
                    CloneReadyTimeout(),
                    cancellationToken);
                if (!writable.Ready && await RetryAtArchiveEndAsync())
                    writable = await WaitForPostgresWritableAsync(client, create.ID, sourceAdminUserCandidates, null,
                        sourceAdminDatabaseCandidates, CloneReadyTimeout(), cancellationToken);
                if (!writable.Ready)
                {
                    return Results.Problem(
                        "postgres.clone_not_writable_preserved",
                        statusCode: StatusCodes.Status500InternalServerError);
                }

                postgresAdminUser = writable.Username ?? postgresAdminUser;
                postgresAdminDatabase = writable.DatabaseName ?? postgresAdminDatabase;

                // Phase 2: Reset postgres password (trust auth allows connection without password).
                var resetPwdResult = await RunContainerCommandAsync(
                    client, create.ID,
                    $"psql -h 127.0.0.1 -p 5432 -U {ShellQuote(postgresAdminUser)} -d {ShellQuote(postgresAdminDatabase)} -c {ShellQuote($"ALTER ROLE {PgQuoteIdentifier(postgresAdminUser)} WITH PASSWORD {PgQuoteLiteral(requestedPassword)};")}",
                    cancellationToken);
                if (resetPwdResult.ExitCode != 0)
                {
                    Console.WriteLine($"[WARN] Falha ao redefinir senha do postgres via trust auth: {resetPwdResult.Output}");
                }

                // Phase 3: Discover actual databases in the restored cluster.
                var discoverResult = await RunContainerCommandAsync(
                    client, create.ID,
                    $"psql -h 127.0.0.1 -p 5432 -U {ShellQuote(postgresAdminUser)} -d {ShellQuote(postgresAdminDatabase)} -tAc {ShellQuote("SELECT datname FROM pg_database WHERE datistemplate = false AND datname != 'postgres' ORDER BY datname")}",
                    cancellationToken);

                var discoveredDatabases = discoverResult.ExitCode == 0 && !string.IsNullOrWhiteSpace(discoverResult.Output)
                    ? discoverResult.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => !string.IsNullOrEmpty(s)).ToList()
                    : new List<string>();

                if (!string.IsNullOrWhiteSpace(request.SourceDatabaseName) && discoveredDatabases.Any(s => string.Equals(s, request.SourceDatabaseName, StringComparison.OrdinalIgnoreCase)))
                {
                    actualSourceDatabaseName = request.SourceDatabaseName;
                }
                else if (discoveredDatabases.Count > 0)
                {
                    actualSourceDatabaseName = discoveredDatabases[0];
                    Console.WriteLine($"[INFO] Banco de dados de origem '{request.SourceDatabaseName}' nao encontrado no cluster restaurado. Usando '{actualSourceDatabaseName}' no lugar. Bancos disponiveis: {string.Join(", ", discoveredDatabases)}");
                }
                else
                {
                    actualSourceDatabaseName = "postgres";
                }

                // Phase 4: Rename database if needed.
                if (!string.IsNullOrWhiteSpace(actualSourceDatabaseName) &&
                    !string.IsNullOrWhiteSpace(request.DatabaseName) &&
                    !string.Equals(actualSourceDatabaseName, request.DatabaseName, StringComparison.OrdinalIgnoreCase))
                {
                    var renameCmd = $"psql -h 127.0.0.1 -p 5432 -U {ShellQuote(postgresAdminUser)} -d {ShellQuote(postgresAdminDatabase)} -c {ShellQuote($"ALTER DATABASE {PgQuoteIdentifier(actualSourceDatabaseName)} RENAME TO {PgQuoteIdentifier(request.DatabaseName)}")}";
                    var renameResult = await RunContainerCommandAsync(client, create.ID, renameCmd, cancellationToken);
                    if (renameResult.ExitCode != 0)
                    {
                        Console.WriteLine($"[WARN] Falha ao renomear base de dados '{actualSourceDatabaseName}' para '{request.DatabaseName}': {renameResult.Output}");
                    }
                    else
                    {
                        Console.WriteLine($"[INFO] Base de dados fisica renomeada com sucesso de '{actualSourceDatabaseName}' para '{request.DatabaseName}'");
                        actualSourceDatabaseName = request.DatabaseName;
                    }
                }

                // Phase 5: Remove trust auth line and reload config (now using password auth).
                var sedRemoveTrust = $"sed -i '/^host all all 127\\.0\\.0\\.1\\/32 trust$/d' /var/lib/postgresql/data/pg_hba.conf";
                await RunContainerCommandAsync(client, create.ID, sedRemoveTrust, cancellationToken);
                await RunContainerCommandAsync(
                    client, create.ID,
                    $"psql -h 127.0.0.1 -p 5432 -U {ShellQuote(postgresAdminUser)} -d {ShellQuote(postgresAdminDatabase)} -c {ShellQuote("SELECT pg_reload_conf();")}",
                    cancellationToken);
            }
            else
            {
                // Clean database: password was set correctly by POSTGRES_PASSWORD during init.
                actualSourceDatabaseName = requestedDatabaseName;
                var writable = await WaitForPostgresWritableAsync(client, create.ID, new[] { postgresAdminUser }, requestedPassword, new[] { postgresAdminDatabase }, CloneReadyTimeout(), cancellationToken);
                if (!writable.Ready)
                {
                    return Results.Problem(
                        "postgres.clone_not_writable_preserved",
                        statusCode: StatusCodes.Status500InternalServerError);
                }

                postgresAdminUser = writable.Username ?? postgresAdminUser;
                postgresAdminDatabase = writable.DatabaseName ?? postgresAdminDatabase;

            }
        }

        if (useCurrentSource)
        {
            var copyResult = await CopyCurrentDatabaseAsync(
                client,
                postgresImage,
                effectiveNetwork,
                containerName,
                postgresAdminUser,
                requestedDatabaseName,
                requestedPassword,
                env,
                cancellationToken);
            restoreLogs = copyResult.Output.Trim();
            if (copyResult.ExitCode != 0)
            {
                return Results.Problem(
                    "postgres.clone_copy_failed_preserved",
                    statusCode: StatusCodes.Status500InternalServerError);
            }
        }

        if (!request.KeepStandby)
        {
            var configureSourceDatabaseName = useCurrentSource ? requestedDatabaseName : actualSourceDatabaseName;
            var configureResult = await ConfigurePostgresBranchAsync(
                client,
                create.ID,
                configureSourceDatabaseName,
                requestedDatabaseName,
                postgresAdminUser,
                requestedUsername,
                requestedPassword,
                configureArchive: !request.DisableArchive,
                cancellationToken);
            if (configureResult.ExitCode != 0)
            {
                return Results.Problem(
                    "postgres.clone_configuration_failed_preserved",
                    statusCode: StatusCodes.Status500InternalServerError);
            }

            if (!string.IsNullOrWhiteSpace(configureResult.Output))
            {
                restoreLogs = string.IsNullOrWhiteSpace(restoreLogs)
                    ? configureResult.Output.Trim()
                    : $"{restoreLogs}\n{configureResult.Output.Trim()}";
            }
        }

        return Results.Ok(new DockerPostgresCloneResponse(containerName, volumeName, hostPort, restoreLogs, postgresBindAddress));
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"PostgreSQL clone {containerName} failed: {ex.GetType().Name}");
        if (ex is DockerApiException dockerEx && dockerEx.StatusCode == System.Net.HttpStatusCode.Conflict)
        {
            return Results.Problem(title: "postgres.clone_name_in_use", statusCode: StatusCodes.Status409Conflict);
        }

        if (targetContainerId != null)
        {
            try
            {
                await client.Containers.InspectContainerAsync(targetContainerId, CancellationToken.None);
            }
            catch (DockerApiException missing) when (missing.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                try
                {
                    var volume = await client.Volumes.InspectAsync(volumeName, CancellationToken.None);
                    if (volumeName.StartsWith("db-pitr-branch-", StringComparison.Ordinal) &&
                        volume.Labels is { } labels && labels.TryGetValue("pitr.provision-operation", out var owner) && owner == volumeOwner &&
                        labels.TryGetValue("pitr.managed", out var managed) && managed == "true" &&
                        labels.TryGetValue("pitr.role", out var role) && role == "postgres-branch" &&
                        !await ContainerExistsAsync(client, containerName, CancellationToken.None))
                        await client.Volumes.RemoveAsync(volumeName, false, CancellationToken.None);
                }
                catch (DockerApiException absent) when (absent.StatusCode == System.Net.HttpStatusCode.NotFound) { }
                catch (Exception cleanupError)
                {
                    Console.Error.WriteLine($"Could not clean up PostgreSQL clone volume {volumeName}: {cleanupError.GetType().Name}");
                }
                return Results.Problem(title: "postgres.clone_target_stopped", statusCode: StatusCodes.Status409Conflict);
            }
            catch (Exception inspectionError)
            {
                Console.Error.WriteLine($"Could not inspect PostgreSQL clone {containerName}: {inspectionError.GetType().Name}");
            }
        }

        // The remote result can be uncertain. Retain both data and runtime evidence.
        return Results.Problem("postgres.clone_failed_preserved");
    }
});

app.MapGet("/api/postgres-standby/{containerName}/status", async (string containerName, IDockerClient client, CancellationToken cancellationToken) =>
{
    var realName = await ResolveContainerRealNameAsync(client, containerName);
    if (!await IsManagedContainer(client, realName))
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    try
    {
        var status = await ReadPostgresStandbyStatusAsync(client, realName, cancellationToken);
        return Results.Ok(status);
    }
    catch (Exception ex)
    {
        return Results.Problem(ex.Message);
    }
});

app.MapPost("/api/postgres-standby/{containerName}/pause", async (string containerName, IDockerClient client, CancellationToken cancellationToken) =>
{
    var realName = await ResolveContainerRealNameAsync(client, containerName);
    if (!await IsManagedContainer(client, realName))
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    var result = await RunStandbySqlAsync(client, realName, "SELECT pg_wal_replay_pause()", cancellationToken);
    if (result.ExitCode != 0)
    {
        return Results.Problem($"Não foi possível congelar o replay: {result.Output.Trim()}", statusCode: StatusCodes.Status500InternalServerError);
    }

    return Results.Ok();
});

app.MapPost("/api/postgres-standby/{containerName}/resume", async (string containerName, IDockerClient client, CancellationToken cancellationToken) =>
{
    var realName = await ResolveContainerRealNameAsync(client, containerName);
    if (!await IsManagedContainer(client, realName))
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    var result = await RunStandbySqlAsync(client, realName, "SELECT pg_wal_replay_resume()", cancellationToken);
    if (result.ExitCode != 0)
    {
        return Results.Problem($"Não foi possível retomar o replay: {result.Output.Trim()}", statusCode: StatusCodes.Status500InternalServerError);
    }

    return Results.Ok();
});

app.MapPost("/api/postgres-standby/{containerName}/delay", async (string containerName, DockerPostgresStandbyDelayRequest request, IDockerClient client, CancellationToken cancellationToken) =>
{
    var realName = await ResolveContainerRealNameAsync(client, containerName);
    if (!await IsManagedContainer(client, realName))
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    if (string.IsNullOrWhiteSpace(request.ApplyDelay))
    {
        return Results.BadRequest("ApplyDelay is required.");
    }

    var applyDelay = request.ApplyDelay.Trim();
    var result = await RunStandbySqlAsync(
        client,
        realName,
        $"ALTER SYSTEM SET recovery_min_apply_delay = {PgQuoteLiteral(applyDelay)}; SELECT pg_reload_conf();",
        cancellationToken);
    if (result.ExitCode != 0)
    {
        return Results.Problem($"Não foi possível atualizar o atraso: {result.Output.Trim()}", statusCode: StatusCodes.Status500InternalServerError);
    }

    return Results.Ok();
});

app.MapPost("/api/postgres-standby/{containerName}/promote", async (string containerName, DockerPostgresStandbyPromoteRequest? request, IDockerClient client, CancellationToken cancellationToken) =>
{
    var realName = await ResolveContainerRealNameAsync(client, containerName);
    if (!await IsManagedContainer(client, realName))
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    try
    {
        if (request?.CatchUp == true)
        {
            var catchUp = await RunStandbySqlAsync(
                client,
                realName,
                "ALTER SYSTEM SET recovery_min_apply_delay = '0'; SELECT pg_reload_conf(); SELECT pg_wal_replay_resume();",
                cancellationToken);
            if (catchUp.ExitCode != 0)
            {
                return Results.Problem($"Não foi possível zerar o atraso para alcançar o WAL restante: {catchUp.Output.Trim()}", statusCode: StatusCodes.Status500InternalServerError);
            }

            var caughtUp = await WaitForStandbyCatchUpAsync(client, realName, TimeSpan.FromMinutes(10), cancellationToken);
            if (!caughtUp)
            {
                return Results.Problem("O espelho não concluiu a aplicação do WAL restante a tempo. Verifique o arquivamento e tente novamente.", statusCode: StatusCodes.Status504GatewayTimeout);
            }

            var promoteCatchUp = await RunStandbySqlAsync(client, realName, "SELECT pg_promote(true, 120)", cancellationToken);
            if (promoteCatchUp.ExitCode != 0)
            {
                return Results.Problem($"O WAL restante foi aplicado, mas a promoção falhou: {promoteCatchUp.Output.Trim()}", statusCode: StatusCodes.Status500InternalServerError);
            }
        }
        else if (!string.IsNullOrWhiteSpace(request?.RecoveryTargetTime))
        {
            var targetTime = request.RecoveryTargetTime;
            if (DateTime.TryParse(targetTime, out var parsedTime))
            {
                targetTime = parsedTime.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss.ffffff") + " UTC";
            }

            var configure = await RunStandbySqlAsync(
                client,
                realName,
                $"ALTER SYSTEM SET recovery_min_apply_delay = '0'; ALTER SYSTEM SET recovery_target_time = {PgQuoteLiteral(targetTime)}; ALTER SYSTEM SET recovery_target_action = 'promote'; SELECT pg_wal_replay_resume();",
                cancellationToken);
            if (configure.ExitCode != 0)
            {
                return Results.Problem($"Não foi possível preparar a promoção até o ponto escolhido: {configure.Output.Trim()}", statusCode: StatusCodes.Status500InternalServerError);
            }

            await client.Containers.RestartContainerAsync(realName, new ContainerRestartParameters { WaitBeforeKillSeconds = 5 }, cancellationToken);
        }
        else
        {
            var promote = await RunStandbySqlAsync(client, realName, "SELECT pg_promote(true, 120)", cancellationToken);
            if (promote.ExitCode != 0)
            {
                return Results.Problem($"Não foi possível promover o banco espelho: {promote.Output.Trim()}", statusCode: StatusCodes.Status500InternalServerError);
            }
        }

        var deadline = DateTime.UtcNow.AddMinutes(3);
        while (DateTime.UtcNow < deadline)
        {
            var status = await RunStandbySqlAsync(client, realName, "SELECT pg_is_in_recovery()", cancellationToken);
            if (status.ExitCode == 0 && status.Output.Trim().Equals("f", StringComparison.OrdinalIgnoreCase))
            {
                return Results.Ok();
            }

            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
        }

        return Results.Problem("O banco espelho foi solicitado a promover, mas ainda permanece em recovery.", statusCode: StatusCodes.Status504GatewayTimeout);
    }
    catch (Exception ex)
    {
        return Results.Problem(ex.Message);
    }
});

async Task<bool> IsManagedContainer(IDockerClient client, string containerName)
{
    try
    {
        if (allowAnyContainer) return true;
        if (containerName.Equals("dunckops-postgres-demo", StringComparison.OrdinalIgnoreCase)) return true;
        if (containerName.StartsWith("soak-", StringComparison.OrdinalIgnoreCase) ||
            containerName.StartsWith("/soak-", StringComparison.OrdinalIgnoreCase) ||
            containerName.StartsWith("dunckops-", StringComparison.OrdinalIgnoreCase) ||
            containerName.StartsWith("/dunckops-", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var containers = await client.Containers.ListContainersAsync(new ContainersListParameters { All = true });
        var target = containers.FirstOrDefault(c => string.Equals(c.ID, containerName, StringComparison.Ordinal)
            || c.Names?.Contains($"/{containerName}") == true || c.Names?.Contains(containerName) == true);
        
        if (target == null) return false;

        // Allowlist check: Must have label pitr.managed=true OR start with db-pitr-
        var hasLabel = target.Labels != null && target.Labels.TryGetValue("pitr.managed", out var val) && val == "true";
        var hasPrefix = target.Names?.Any(n => n.StartsWith("/db-pitr-") || n.StartsWith("db-pitr-") || n.StartsWith("/dbpitr-") || n.StartsWith("dbpitr-")) == true;
        
        // Let's also allow Coolify-managed containers if explicitly requested, but strictly limited for MVP
        return hasLabel || hasPrefix;
    }
    catch
    {
        return false;
    }
}

static async Task<bool> ContainerExistsAsync(IDockerClient client, string containerName, CancellationToken cancellationToken)
{
    try
    {
        await client.Containers.InspectContainerAsync(containerName, cancellationToken);
        return true;
    }
    catch (DockerContainerNotFoundException)
    {
        return false;
    }
}

app.MapPost("/api/containers/{containerName}/stop", async (string containerName, IDockerClient client) =>
{
    var realName = await ResolveContainerRealNameAsync(client, containerName);
    if (!await ContainerExistsAsync(client, realName, CancellationToken.None))
    {
        return Results.Ok();
    }

    if (!await IsManagedContainer(client, realName))
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    try
    {
        var inspect = await client.Containers.InspectContainerAsync(realName);
        if (inspect.State?.Running != true)
        {
            return Results.Ok();
        }

        var success = await client.Containers.StopContainerAsync(realName, new ContainerStopParameters { WaitBeforeKillSeconds = 5 });
        return success ? Results.Ok() : Results.BadRequest("Could not stop container");
    }
    catch (Exception ex)
    {
        return Results.Problem(ex.Message);
    }
});

app.MapPost("/api/containers/{containerName}/start", async (string containerName, IDockerClient client, CancellationToken cancellationToken) =>
{
    var realName = await ResolveContainerRealNameAsync(client, containerName);
    if (!await IsManagedContainer(client, realName))
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    try
    {
        var inspect = await client.Containers.InspectContainerAsync(realName, cancellationToken);
        if (inspect.State?.Running == true)
        {
            return Results.Ok();
        }

        var success = await client.Containers.StartContainerAsync(realName, new ContainerStartParameters(), cancellationToken);
        return success ? Results.Ok() : Results.BadRequest("Could not start container");
    }
    catch (Exception ex)
    {
        return Results.Problem(ex.Message);
    }
});

app.MapPost("/api/containers/{containerName}/restart", async (string containerName, IDockerClient client) =>
{
    var realName = await ResolveContainerRealNameAsync(client, containerName);
    if (!await IsManagedContainer(client, realName))
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    try
    {
        await client.Containers.RestartContainerAsync(realName, new ContainerRestartParameters { WaitBeforeKillSeconds = 5 });
        return Results.Ok();
    }
    catch (Exception ex)
    {
        return Results.Problem(ex.Message);
    }
});

app.MapPost("/api/containers/{containerName}/exec", async (string containerName, [FromBody] ContainerExecRequest request, IDockerClient client, CancellationToken cancellationToken) =>
{
    var realName = await ResolveContainerRealNameAsync(client, containerName);
    if (!await IsManagedContainer(client, realName))
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    try
    {
        var execCreateParams = new ContainerExecCreateParameters
        {
            AttachStdout = true,
            AttachStderr = true,
            Cmd = request.Command,
            User = request.User ?? "root"
        };

        var exec = await client.Exec.ExecCreateContainerAsync(realName, execCreateParams, cancellationToken);
        
        using var stream = await client.Exec.StartAndAttachContainerExecAsync(exec.ID, false, cancellationToken);
        
        var output = await stream.ReadOutputToEndAsync(cancellationToken);
        
        var inspect = await client.Exec.InspectContainerExecAsync(exec.ID, cancellationToken);
        
        return Results.Ok(new ContainerExecResponse(
            (int)inspect.ExitCode,
            output.stdout,
            output.stderr
        ));
    }
    catch (Exception ex)
    {
        return Results.Problem(ex.Message);
    }
});

app.MapDelete("/api/containers/{containerName}", async (string containerName, [FromQuery] bool? removeVolumes, IDockerClient client) =>
{
    var realName = await ResolveContainerRealNameAsync(client, containerName);
    if (!await ContainerExistsAsync(client, realName, CancellationToken.None))
    {
        return Results.Ok();
    }

    if (!await IsManagedContainer(client, realName))
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    try
    {
        List<string> volumesToRemove = new();
        if (removeVolumes == true)
        {
            try
            {
                var inspect = await client.Containers.InspectContainerAsync(realName);
                if (inspect.Mounts != null)
                {
                    foreach (var mount in inspect.Mounts)
                    {
                        if (mount.Type == "volume" && !string.IsNullOrEmpty(mount.Name))
                        {
                            var dataMount = mount.Destination is "/var/lib/postgresql" or "/var/lib/postgresql/data" or "/var/lib/mysql" or "/data/db" or "/var/lib/cassandra";
                            if (!dataMount) continue;
                            var volume = await client.Volumes.InspectAsync(mount.Name);
                            var labels = inspect.Config.Labels;
                            var owned = labels != null && volume.Labels != null &&
                                labels.TryGetValue("pitr.company-id", out var company) &&
                                labels.TryGetValue("pitr.provision-operation", out var operation) &&
                                volume.Labels.TryGetValue("pitr.company-id", out var volumeCompany) && volumeCompany == company &&
                                volume.Labels.TryGetValue("pitr.provision-operation", out var volumeOperation) && volumeOperation == operation;
                            if (owned || mount.Name.StartsWith("db-pitr-", StringComparison.Ordinal))
                                volumesToRemove.Add(mount.Name);
                        }
                    }
                }
            }
            catch (DockerApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return Results.Problem(statusCode: 409, title: "container_cleanup_inspection_failed");
            }
        }

        // The database's internet proxy (if any) goes first: it would keep the network and a public port for nothing.
        var removedTarget = await client.Containers.InspectContainerAsync(realName);
        await EngineProvisioning.RemoveProxiesAsync(client, removedTarget.ID, CancellationToken.None);
        // RemoveVolumes drops only anonymous volumes (image VOLUME entries); named data volumes are handled below.
        await client.Containers.RemoveContainerAsync(realName, new ContainerRemoveParameters { Force = true, RemoveVolumes = true });

        foreach (var volName in volumesToRemove)
        {
            // Managed helpers (backup runtime, validation) that still mount this database volume work for the database
            // being deleted: stop them so the volume can go. Anything not managed by DunckOps keeps it and fails below.
            for (var attempt = 0; ; attempt++)
            {
                var users = await client.Containers.ListContainersAsync(new ContainersListParameters
                {
                    All = true,
                    Filters = new Dictionary<string, IDictionary<string, bool>> { ["volume"] = new Dictionary<string, bool> { [volName] = true } }
                });
                foreach (var user in users.Where(c => c.Labels?.TryGetValue("pitr.managed", out var managed) == true && managed == "true"))
                    await client.Containers.RemoveContainerAsync(user.ID, new ContainerRemoveParameters { Force = true, RemoveVolumes = true });
                try
                {
                    await client.Volumes.RemoveAsync(volName, false);
                    break;
                }
                catch (DockerApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { break; }
                catch (DockerApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Conflict && attempt < 5)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2));
                }
            }
        }

        return Results.Ok();
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"[containers] cleanup of {realName} failed: {ex.GetType().Name}: {ex.Message}");
        return Results.Problem(statusCode: 500, title: "container_cleanup_failed");
    }
});

// "Local disk / NAS" content is written by several uids (PostgreSQL 70, runtimes as root, API 1001) and WAL-G creates
// 0755 directories, so the API cannot always remove a database folder. A short-lived helper from this agent's own image
// (root, no network, only the backups volume) removes one relative folder inside that volume.
app.MapPost("/api/local-backups/purge", async ([FromBody] LocalBackupPurgeRequest request, IDockerClient client, IConfiguration cfg, CancellationToken ct) =>
{
    var path = request.Path?.Trim('/') ?? "";
    var segments = path.Split('/');
    // Engine-owned roots hold every database's snapshots/dumps: a database folder never starts there.
    string[] reserved = ["mongodb", "cassandra", "logical", "logical-backups", "physical-snapshots", "engine-artifacts",
        "mysql-log-collections", "mysql-operations", "dunckops-internal-backups"];
    if (path.Length is 0 or > 400 || segments.Any(s => s is "" or "." or ".." || !Regex.IsMatch(s, @"\A[A-Za-z0-9._-]{1,128}\z")) ||
        reserved.Contains(segments[0], StringComparer.OrdinalIgnoreCase))
        return Results.BadRequest(new { code = "local_backup_path_invalid" });
    var volume = cfg["DUNCKOPS_LOCAL_BACKUP_VOLUME"] ?? "dunckops-local-backups";
    var self = await client.Containers.InspectContainerAsync(Environment.MachineName, ct);
    var helper = await client.Containers.CreateContainerAsync(new CreateContainerParameters
    {
        Image = self.Image,
        Name = $"db-pitr-backup-purge-{Guid.NewGuid():N}",
        User = "0:0",
        Entrypoint = new[] { "rm", "-rf", "--", $"/backups/{path}" },
        Labels = new Dictionary<string, string> { ["pitr.managed"] = "true", ["pitr.role"] = "local-backup-purge" },
        HostConfig = new HostConfig
        {
            NetworkMode = "none",
            Mounts = new List<Mount> { new() { Type = "volume", Source = volume, Target = "/backups" } }
        }
    }, ct);
    try
    {
        await client.Containers.StartContainerAsync(helper.ID, new ContainerStartParameters(), ct);
        var exit = await client.Containers.WaitContainerAsync(helper.ID, ct);
        return exit.StatusCode == 0 ? Results.NoContent() : Results.Problem(statusCode: 500, title: "local_backup_purge_failed");
    }
    finally
    {
        try { await client.Containers.RemoveContainerAsync(helper.ID, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, CancellationToken.None); }
        catch (DockerApiException) { }
    }
});

app.MapDelete("/api/volumes/{volumeName}", async (string volumeName, IDockerClient client) =>
{
    // Volume labels check
    try
    {
        var volume = await client.Volumes.InspectAsync(volumeName);
        var hasLabel = volume.Labels != null && volume.Labels.TryGetValue("pitr.managed", out var val) && val == "true";
        var hasPrefix = volume.Name.StartsWith("db-pitr-");

        if (!allowAnyContainer && !hasLabel && !hasPrefix)
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        await client.Volumes.RemoveAsync(volumeName, true);
        return Results.Ok();
    }
    catch (Exception ex)
    {
        return Results.Problem(ex.Message);
    }
});

// Proxies from a previous agent image move to this one; orphaned proxies are removed.
app.Lifetime.ApplicationStarted.Register(() => _ = Task.Run(async () =>
{
    try { await EngineProvisioning.RefreshProxiesAsync(app.Services.GetRequiredService<IDockerClient>(), app.Configuration, app.Lifetime.ApplicationStopping); }
    catch (Exception ex) when (ex is not OperationCanceledException) { Console.WriteLine($"[public-access] refresh skipped: {ex.Message}"); }
}));
app.Run();
return 0;

static string SanitizeDockerName(string value)
{
    var chars = value.ToLowerInvariant().Select(ch => char.IsLetterOrDigit(ch) ? ch : '-').ToArray();
    var cleaned = new string(chars).Trim('-');
    return string.IsNullOrWhiteSpace(cleaned) ? "clone" : cleaned;
}

static string ShellQuote(string value) => "'" + value.Replace("'", "'\"'\"'") + "'";

// Technical output stays in the agent log (passwords removed); callers get a stable code the API translates.
static IResult PostgresImportProblem(string stage, string code, string output, params PostgresImportConnection[] connections)
{
    var safe = output.Trim();
    foreach (var connection in connections)
        if (!string.IsNullOrEmpty(connection.Password)) safe = safe.Replace(connection.Password, "***", StringComparison.Ordinal);
    Console.Error.WriteLine($"PostgreSQL import failed at {stage} ({code}): {(safe.Length > 2000 ? safe[^2000..] : safe)}");
    return Results.Problem(title: code, statusCode: StatusCodes.Status400BadRequest);
}

static string ClassifyPostgresSourceFailure(string output)
{
    bool Has(params string[] values) => values.Any(value => output.Contains(value, StringComparison.OrdinalIgnoreCase));
    if (Has("authentication failed", "no pg_hba.conf entry", "permission denied for database", "connection is insecure") ||
        Regex.IsMatch(output, "(role|database) \"[^\"]*\" does not exist", RegexOptions.IgnoreCase))
        return "postgres.import_source_auth_failed";
    if (Has("could not translate host name", "connection refused", "timeout expired", "timed out", "no route to host", "network is unreachable"))
        return "postgres.import_source_unreachable";
    return "postgres.import_source_export_failed";
}

// The copy runs in a container of the same Docker network as the new database: reach it there, not through the published
// host port, which a host firewall such as ufw drops. Falls back to the address sent by the API.
static async Task<PostgresImportConnection> ResolvePostgresImportTargetAsync(
    IDockerClient client, DockerPostgresImportRequest request, string? networkMode, CancellationToken cancellationToken)
{
    if (string.IsNullOrWhiteSpace(request.TargetContainer)) return request.Target;
    try
    {
        var target = await client.Containers.InspectContainerAsync(request.TargetContainer, cancellationToken);
        var networks = target.NetworkSettings?.Networks;
        if (networks is null) return request.Target;
        // User-defined networks resolve the short container ID; the default bridge has no DNS, so use the address.
        if (!string.IsNullOrWhiteSpace(networkMode))
            return networks.ContainsKey(networkMode) ? request.Target with { Host = target.ID[..12], Port = 5432 } : request.Target;
        return networks.TryGetValue("bridge", out var bridge) && !string.IsNullOrWhiteSpace(bridge.IPAddress)
            ? request.Target with { Host = bridge.IPAddress, Port = 5432 } : request.Target;
    }
    catch (DockerContainerNotFoundException) { return request.Target; }
}

// Copying from a database managed on this same server: its port may listen only on loopback, so reach it by container.
static async Task<PostgresImportConnection> ResolveManagedPostgresSourceAsync(
    IDockerClient client, PostgresImportConnection source, string? networkMode, CancellationToken cancellationToken)
{
    if (!string.Equals(source.Host, "host.docker.internal", StringComparison.OrdinalIgnoreCase)) return source;
    var containers = await client.Containers.ListContainersAsync(new ContainersListParameters
    {
        Filters = new Dictionary<string, IDictionary<string, bool>> { ["label"] = new Dictionary<string, bool> { ["pitr.managed=true"] = true } }
    }, cancellationToken);
    var match = containers.FirstOrDefault(c => c.Ports?.Any(p => p.PublicPort == source.Port && p.PrivatePort == 5432) == true);
    if (match?.NetworkSettings?.Networks is not { } networks) return source;
    if (!string.IsNullOrWhiteSpace(networkMode))
        return networks.ContainsKey(networkMode) ? source with { Host = match.ID[..12], Port = 5432 } : source;
    return networks.TryGetValue("bridge", out var bridge) && !string.IsNullOrWhiteSpace(bridge.IPAddress)
        ? source with { Host = bridge.IPAddress, Port = 5432 } : source;
}

static bool IsValidPostgresImportConnection(PostgresImportConnection connection) =>
    !string.IsNullOrWhiteSpace(connection.Host) &&
    connection.Port is > 0 and <= 65535 &&
    !string.IsNullOrWhiteSpace(connection.Database) &&
    !string.IsNullOrWhiteSpace(connection.Username) &&
    !string.IsNullOrWhiteSpace(connection.Password);

static bool TryResolveServerMajor(string serverVersionNumber, out int major, out bool requiresVersionUpgrade)
{
    major = 0;
    requiresVersionUpgrade = false;
    if (!long.TryParse(serverVersionNumber.Trim(), out var versionNumber) || versionNumber < 80000)
    {
        return false;
    }

    major = (int)(versionNumber / 10000);
    if (major < 10)
    {
        requiresVersionUpgrade = true;
        return major >= 8;
    }

    return major <= 99;
}

static bool IsPostgresPreRelease(string? version) =>
    !string.IsNullOrWhiteSpace(version) &&
    Regex.IsMatch(version, @"(?:alpha|beta|rc|devel|snapshot)", RegexOptions.IgnoreCase);

static async Task EnsurePostgresRuntimeImageAsync(
    IDockerClient client,
    string image,
    string major,
    CancellationToken cancellationToken)
{
    if (!int.TryParse(major, out var parsedMajor) || parsedMajor is < 10 or > 99)
    {
        throw new InvalidOperationException($"Major PostgreSQL inválido para bootstrap automático: '{major}'.");
    }

    // An image built by an older agent keeps its old wal-push wrapper (e.g. without umask): rebuild it on the next use.
    static bool Current(ImageInspectResponse inspected) =>
        inspected.Config?.Labels?.TryGetValue("pitr.runtime-template", out var template) == true && template == PostgresRuntimeTemplate.Version;
    try
    {
        if (Current(await client.Images.InspectImageAsync(image, cancellationToken))) return;
    }
    catch (DockerImageNotFoundException)
    {
        // A imagem runtime é construída localmente sobre postgres:<major>-alpine no primeiro uso.
    }

    var buildLock = PostgresRuntimeImageBuildCoordinator.Locks.GetOrAdd(image, _ => new SemaphoreSlim(1, 1));
    await buildLock.WaitAsync(cancellationToken);
    try
    {
        try
        {
            if (Current(await client.Images.InspectImageAsync(image, cancellationToken))) return;
        }
        catch (DockerImageNotFoundException)
        {
            // Outro job não concluiu a preparação; continua com o build local.
        }

        Console.WriteLine($"[INFO] Preparando runtime local para PostgreSQL {parsedMajor} a partir da imagem oficial postgres:{parsedMajor}-alpine.");
        await BuildPostgresRuntimeImageAsync(client, image, parsedMajor, cancellationToken);

        await ValidatePostgresRuntimeImageAsync(client, image, cancellationToken);
    }
    finally
    {
        buildLock.Release();
    }
}

static async Task BuildPostgresRuntimeImageAsync(
    IDockerClient client,
    string image,
    int major,
    CancellationToken cancellationToken)
{
    var buildMessages = new ConcurrentQueue<string>();
    using var buildContext = new MemoryStream();
    using (var tar = new TarWriter(buildContext, TarEntryFormat.Pax, leaveOpen: true))
    {
        AddBuildContextTextFile(tar, "Dockerfile", GetPostgresRuntimeDockerfile());
        AddBuildContextTextFile(tar, "wal-push-wrapper.sh", GetPostgresWalPushWrapper());
        AddBuildContextTextFile(tar, "init-query-performance.sql", "CREATE EXTENSION IF NOT EXISTS pg_stat_statements;\n");
    }

    buildContext.Position = 0;
    await client.Images.BuildImageFromDockerfileAsync(
        new ImageBuildParameters
        {
            Dockerfile = "Dockerfile",
            Tags = new List<string> { image },
            Pull = "true",
            Remove = true,
            BuildArgs = new Dictionary<string, string> { ["POSTGRES_MAJOR"] = major.ToString() },
            Labels = new Dictionary<string, string>
            {
                ["pitr.managed"] = "true",
                ["pitr.role"] = "postgres-runtime",
                ["pitr.postgres-major"] = major.ToString(),
                ["pitr.runtime-template"] = PostgresRuntimeTemplate.Version
            }
        },
        buildContext,
        Array.Empty<AuthConfig>(),
        new Dictionary<string, string>(),
        new Progress<JSONMessage>(message =>
        {
            var detail = message.ErrorMessage ?? message.Error?.Message ?? message.Stream ?? message.Status;
            if (!string.IsNullOrWhiteSpace(detail))
            {
                buildMessages.Enqueue(detail.Trim());
            }
        }),
        cancellationToken);

    try
    {
        await client.Images.InspectImageAsync(image, cancellationToken);
    }
    catch (DockerImageNotFoundException ex)
    {
        var details = string.Join(" ", buildMessages.TakeLast(5));
        throw new InvalidOperationException($"O Docker não criou a imagem runtime '{image}'. {details}".Trim(), ex);
    }
}

static void AddBuildContextTextFile(TarWriter tar, string name, string content)
{
    var entry = new PaxTarEntry(TarEntryType.RegularFile, name)
    {
        DataStream = new MemoryStream(Encoding.UTF8.GetBytes(content))
    };
    tar.WriteEntry(entry);
    entry.DataStream?.Dispose();
}

static string GetPostgresRuntimeDockerfile() => """
ARG POSTGRES_MAJOR
FROM postgres:${POSTGRES_MAJOR}-alpine

RUN apk add --no-cache ca-certificates curl gcompat

ARG WALG_VERSION=3.0.5
ARG TARGETARCH
RUN set -eux; \
    arch="${TARGETARCH:-amd64}"; \
    case "$arch" in \
      amd64) walg_asset="wal-g-pg-ubuntu-20.04-amd64" ;; \
      arm64) walg_asset="wal-g-pg-ubuntu20.04-aarch64" ;; \
      *) echo "Unsupported architecture: $arch" >&2; exit 1 ;; \
    esac; \
    curl -fsSL -o /usr/local/bin/wal-g \
      "https://github.com/wal-g/wal-g/releases/download/v${WALG_VERSION}/${walg_asset}"; \
    chmod +x /usr/local/bin/wal-g; \
    wal-g --version

COPY wal-push-wrapper.sh /usr/local/bin/wal-push-wrapper.sh
RUN chmod +x /usr/local/bin/wal-push-wrapper.sh
COPY init-query-performance.sql /docker-entrypoint-initdb.d/20-query-performance.sql
RUN mkdir -p /var/lib/postgresql/wal_archive && chown -R postgres:postgres /var/lib/postgresql/wal_archive
CMD ["postgres", "-c", "archive_mode=on", "-c", "archive_command=/usr/local/bin/wal-push-wrapper.sh %p", "-c", "shared_preload_libraries=pg_stat_statements"]
""";

static string GetPostgresWalPushWrapper() => """
#!/bin/sh
set -e

WAL_FILE="$1"
if [ -n "$WALG_S3_PREFIX" ] || [ -n "$WALG_FILE_PREFIX" ] || [ -n "$WALG_AZ_PREFIX" ] || [ -n "$WALG_SSH_PREFIX" ]; then
    umask 0002
    wal-g wal-push "$WAL_FILE"
else
    WAL_BASENAME=$(basename "$WAL_FILE")
    if [ ! -f "/var/lib/postgresql/wal_archive/$WAL_BASENAME" ]; then
        cp "$WAL_FILE" "/var/lib/postgresql/wal_archive/$WAL_BASENAME"
    fi
fi
""";

static async Task ValidatePostgresRuntimeImageAsync(IDockerClient client, string image, CancellationToken cancellationToken)
{
    var container = await client.Containers.CreateContainerAsync(new CreateContainerParameters
    {
        Image = image,
        Name = $"db-pitr-postgres-runtime-check-{Guid.NewGuid():N}",
        Entrypoint = new[] { "/bin/sh" },
        Cmd = new[] { "-lc", "postgres --version && wal-g --version" },
        Labels = new Dictionary<string, string>
        {
            ["pitr.managed"] = "true",
            ["pitr.role"] = "postgres-runtime-check"
        }
    }, cancellationToken);

    try
    {
        await client.Containers.StartContainerAsync(container.ID, new ContainerStartParameters(), cancellationToken);
        var wait = await client.Containers.WaitContainerAsync(container.ID, cancellationToken);
        if (wait.StatusCode != 0)
        {
            var logs = await client.Containers.GetContainerLogsAsync(container.ID, false, new ContainerLogsParameters { ShowStdout = true, ShowStderr = true }, cancellationToken);
            var (stdout, stderr) = await logs.ReadOutputToEndAsync(cancellationToken);
            throw new InvalidOperationException($"A validação do runtime PostgreSQL falhou. {stdout.Trim()} {stderr.Trim()}".Trim());
        }
    }
    finally
    {
        try { await client.Containers.RemoveContainerAsync(container.ID, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, CancellationToken.None); } catch { }
    }
}

static async Task EnsurePostgresClientImageAsync(IDockerClient client, int major, CancellationToken cancellationToken)
{
    var image = $"postgres:{major}-alpine";
    try
    {
        await client.Images.InspectImageAsync(image, cancellationToken);
    }
    catch (DockerImageNotFoundException)
    {
        await client.Images.CreateImageAsync(
            new ImagesCreateParameters { FromImage = "postgres", Tag = $"{major}-alpine" },
            null,
            new Progress<JSONMessage>());
    }
}

static async Task<string?> ResolveEffectiveDockerNetworkAsync(
    IDockerClient client,
    string? configuredNetwork,
    CancellationToken cancellationToken)
{
    if (!string.IsNullOrWhiteSpace(configuredNetwork))
    {
        return configuredNetwork.Trim();
    }

    try
    {
        var networks = await client.Networks.ListNetworksAsync(null, cancellationToken);
        if (networks.Any(network => string.Equals(network.Name, "dunckops-platform_default", StringComparison.Ordinal)))
        {
            return "dunckops-platform_default";
        }
    }
    catch
    {
        // Best effort fallback to default network when network inspection is unavailable.
    }

    return null;
}

async Task<string> ResolvePostgresBackupRuntimeImageAsync(
    IDockerClient client,
    IConfiguration configuration,
    string configuredBackupRuntimeImage,
    string runtimeImagePrefix,
    IReadOnlyDictionary<string, string>? environment,
    string? sourceContainerName,
    CancellationToken cancellationToken)
{
    try
    {
        await RuntimeImageCache.EnsureAsync(client, configuration, configuredBackupRuntimeImage, cancellationToken);
        return configuredBackupRuntimeImage;
    }
    catch (DockerImageNotFoundException)
    {
        // Fall back to the version-specific PostgreSQL runtime image with WAL-G.
    }

    string? resolvedMajor = null;
    if (environment != null && environment.TryGetValue("POSTGRES_VERSION", out var pgVersion) && !string.IsNullOrWhiteSpace(pgVersion))
    {
        resolvedMajor = ResolvePostgresMajor(pgVersion);
    }

    if (string.IsNullOrWhiteSpace(resolvedMajor) && !string.IsNullOrWhiteSpace(sourceContainerName))
    {
        try
        {
            var realName = await ResolveContainerRealNameAsync(client, sourceContainerName);
            var sourceInspect = await client.Containers.InspectContainerAsync(realName, cancellationToken);
            resolvedMajor = await ResolvePostgresMajorAsync(
                client,
                realName,
                sourceInspect.Config?.Image,
                environment != null ? new Dictionary<string, string>(environment) : new Dictionary<string, string>(),
                cancellationToken);
        }
        catch
        {
            // Ignore inspection failures and continue with local/default major resolution.
        }
    }

    if (string.IsNullOrWhiteSpace(resolvedMajor))
    {
        var localMajors = await GetLocalPostgresMajorsAsync(client, runtimeImagePrefix, cancellationToken);
        if (localMajors.Count > 0)
        {
            resolvedMajor = localMajors.Max().ToString();
        }
    }

    resolvedMajor ??= "15";
    var postgresRuntimeImage = BuildPostgresImageTag(resolvedMajor, runtimeImagePrefix);
    await EnsurePostgresRuntimeImageAsync(client, postgresRuntimeImage, resolvedMajor, cancellationToken);
    return postgresRuntimeImage;
}

static async Task<(int ExitCode, string Output)> RunPostgresClientCommandAsync(
    IDockerClient client,
    int major,
    PostgresImportConnection connection,
    string command,
    string? networkMode,
    CancellationToken cancellationToken)
{
    await EnsurePostgresClientImageAsync(client, major, cancellationToken);
    var container = await client.Containers.CreateContainerAsync(new CreateContainerParameters
    {
        Image = $"postgres:{major}-alpine",
        Name = $"db-pitr-postgres-client-{Guid.NewGuid():N}",
        Entrypoint = new[] { "/bin/sh" },
        Cmd = new[] { "-lc", command },
        Env = new List<string>
        {
            $"PGHOST={connection.Host}",
            $"PGPORT={connection.Port}",
            $"PGDATABASE={connection.Database}",
            $"PGUSER={connection.Username}",
            $"PGPASSWORD={connection.Password}",
            "PGCONNECT_TIMEOUT=15"
        },
        HostConfig = new HostConfig
        {
            AutoRemove = false,
            NetworkMode = string.IsNullOrWhiteSpace(networkMode) ? null : networkMode,
            ExtraHosts = new List<string> { "host.docker.internal:host-gateway" }
        },
        Labels = new Dictionary<string, string>
        {
            ["pitr.managed"] = "true",
            ["pitr.role"] = "postgres-import-client"
        }
    }, cancellationToken);

    try
    {
        await client.Containers.StartContainerAsync(container.ID, new ContainerStartParameters(), cancellationToken);
        var wait = await client.Containers.WaitContainerAsync(container.ID, cancellationToken);
        var logs = await client.Containers.GetContainerLogsAsync(container.ID, false, new ContainerLogsParameters { ShowStdout = true, ShowStderr = true }, cancellationToken);
        var (stdout, stderr) = await logs.ReadOutputToEndAsync(cancellationToken);
        return ((int)wait.StatusCode, $"{stdout.Trim()}\n{stderr.Trim()}".Trim());
    }
    finally
    {
        try { await client.Containers.RemoveContainerAsync(container.ID, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, CancellationToken.None); } catch { }
    }
}

static async Task<(int ExitCode, string Output)> RunPostgresImportCommandAsync(
    IDockerClient client,
    DockerPostgresImportRequest request,
    string? networkMode,
    CancellationToken cancellationToken)
{
    await EnsurePostgresClientImageAsync(client, request.ServerMajor, cancellationToken);
    const string command = "umask 077; trap 'rm -f /tmp/import.dump' EXIT; " +
        "PGPASSWORD=\"$SOURCE_PASSWORD\" pg_dump -h \"$SOURCE_HOST\" -p \"$SOURCE_PORT\" -U \"$SOURCE_USERNAME\" -d \"$SOURCE_DATABASE\" --format=custom --no-owner --no-acl --no-tablespaces --file=/tmp/import.dump || exit 81; " +
        "PGPASSWORD=\"$TARGET_PASSWORD\" pg_restore --exit-on-error --no-owner --no-acl --no-tablespaces -h \"$TARGET_HOST\" -p \"$TARGET_PORT\" -U \"$TARGET_USERNAME\" -d \"$TARGET_DATABASE\" /tmp/import.dump || exit 82";
    var container = await client.Containers.CreateContainerAsync(new CreateContainerParameters
    {
        Image = $"postgres:{request.ServerMajor}-alpine",
        Name = $"db-pitr-postgres-import-{Guid.NewGuid():N}",
        Entrypoint = new[] { "/bin/sh" },
        Cmd = new[] { "-lc", command },
        Env = new List<string>
        {
            $"SOURCE_HOST={request.Source.Host}",
            $"SOURCE_PORT={request.Source.Port}",
            $"SOURCE_DATABASE={request.Source.Database}",
            $"SOURCE_USERNAME={request.Source.Username}",
            $"SOURCE_PASSWORD={request.Source.Password}",
            $"TARGET_HOST={request.Target.Host}",
            $"TARGET_PORT={request.Target.Port}",
            $"TARGET_DATABASE={request.Target.Database}",
            $"TARGET_USERNAME={request.Target.Username}",
            $"TARGET_PASSWORD={request.Target.Password}",
            "PGCONNECT_TIMEOUT=15"
        },
        HostConfig = new HostConfig
        {
            AutoRemove = false,
            NetworkMode = string.IsNullOrWhiteSpace(networkMode) ? null : networkMode,
            ExtraHosts = new List<string> { "host.docker.internal:host-gateway" }
        },
        Labels = new Dictionary<string, string>
        {
            ["pitr.managed"] = "true",
            ["pitr.role"] = "postgres-import-client"
        }
    }, cancellationToken);

    try
    {
        await client.Containers.StartContainerAsync(container.ID, new ContainerStartParameters(), cancellationToken);
        var wait = await client.Containers.WaitContainerAsync(container.ID, cancellationToken);
        var logs = await client.Containers.GetContainerLogsAsync(container.ID, false, new ContainerLogsParameters { ShowStdout = true, ShowStderr = true }, cancellationToken);
        var (stdout, stderr) = await logs.ReadOutputToEndAsync(cancellationToken);
        return ((int)wait.StatusCode, $"{stdout.Trim()}\n{stderr.Trim()}".Trim());
    }
    finally
    {
        try { await client.Containers.RemoveContainerAsync(container.ID, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, CancellationToken.None); } catch { }
    }
}

static long ToDockerDurationNanoseconds(TimeSpan value) => (long)(value.TotalMilliseconds * 1_000_000);

static string BuildDockerName(string prefix, string name)
{
    var suffix = Guid.NewGuid().ToString("N")[..12];
    var value = $"{prefix}-{name}-{suffix}";
    return value[..Math.Min(63, value.Length)];
}

static bool IsPostgresClientEnvironment(string key) =>
    key.Equals("PGHOST", StringComparison.OrdinalIgnoreCase) ||
    key.Equals("PGPORT", StringComparison.OrdinalIgnoreCase) ||
    key.Equals("PGDATABASE", StringComparison.OrdinalIgnoreCase) ||
    key.Equals("PGUSER", StringComparison.OrdinalIgnoreCase) ||
    key.Equals("PGPASSWORD", StringComparison.OrdinalIgnoreCase);

static bool IsSensitiveEnvironmentKey(string key) =>
    key.Contains("PASSWORD", StringComparison.OrdinalIgnoreCase) ||
    key.Contains("SECRET", StringComparison.OrdinalIgnoreCase) ||
    key.Contains("TOKEN", StringComparison.OrdinalIgnoreCase) ||
    key.Contains("KEY", StringComparison.OrdinalIgnoreCase);

static async Task<(bool Ready, string Status)> WaitForContainerReadyAsync(IDockerClient client, string containerId, TimeSpan timeout, CancellationToken cancellationToken)
{
    var deadline = DateTime.UtcNow.Add(timeout);
    while (DateTime.UtcNow < deadline)
    {
        var inspect = await client.Containers.InspectContainerAsync(containerId, cancellationToken);
        var state = inspect.State;
        if (state == null)
        {
            return (false, "unknown");
        }

        if (state.Running != true)
        {
            return (false, state.Status ?? "not_running");
        }

        var healthStatus = state.Health?.Status;
        if (string.Equals(healthStatus, "healthy", StringComparison.OrdinalIgnoreCase))
        {
            return (true, "healthy");
        }

        if (string.IsNullOrWhiteSpace(healthStatus))
        {
            return (true, state.Status ?? "running");
        }

        if (string.Equals(healthStatus, "unhealthy", StringComparison.OrdinalIgnoreCase))
        {
            return (false, "unhealthy");
        }

        await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
    }

    return (false, "timeout_waiting_for_health");
}

static async Task<(bool Ready, string Status, string? Username, string? DatabaseName)> WaitForPostgresWritableAsync(
    IDockerClient client,
    string containerId,
    IEnumerable<string> usernames,
    string? password,
    IEnumerable<string> databaseNames,
    TimeSpan timeout,
    CancellationToken cancellationToken)
{
    var deadline = DateTime.UtcNow.Add(timeout);
    var userCandidates = usernames
        .Where(value => !string.IsNullOrWhiteSpace(value))
        .Select(value => value.Trim())
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();
    var databaseCandidates = databaseNames
        .Where(value => !string.IsNullOrWhiteSpace(value))
        .Select(value => value.Trim())
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    while (DateTime.UtcNow < deadline)
    {
        // A recovery that ended with FATAL stops the postmaster: report it now instead of polling until the deadline.
        var state = (await client.Containers.InspectContainerAsync(containerId, cancellationToken)).State;
        if (state?.Running != true)
            return (false, "container_not_running", null, null);
        foreach (var databaseName in databaseCandidates)
        {
            foreach (var username in userCandidates)
            {
                var passwordPrefix = !string.IsNullOrEmpty(password) ? $"PGPASSWORD={ShellQuote(password)} " : "";
                var result = await RunContainerCommandAsync(
                    client,
                    containerId,
                    $"{passwordPrefix}psql -v ON_ERROR_STOP=1 -h 127.0.0.1 -p 5432 -U {ShellQuote(username)} -d {ShellQuote(databaseName)} -tAc {ShellQuote("SELECT NOT pg_is_in_recovery()")}",
                    cancellationToken);

                var output = result.Output.Trim();
                if (result.ExitCode == 0 && output.Equals("t", StringComparison.OrdinalIgnoreCase))
                {
                    return (true, "writable", username, databaseName);
                }
            }
        }

        await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
    }

    return (false, "timeout_waiting_for_writable_postgres", null, null);
}

static string? TryGetEnvironmentValue(IReadOnlyDictionary<string, string> environment, string key)
{
    if (environment.TryGetValue(key, out var value))
    {
        return value;
    }

    foreach (var pair in environment)
    {
        if (pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
        {
            return pair.Value;
        }
    }

    return null;
}

static string[] BuildCandidateValues(params string?[] values)
{
    return values
        .Where(value => !string.IsNullOrWhiteSpace(value))
        .Select(value => value!.Trim())
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();
}

static Dictionary<string, string> ParseEnvironmentVariables(IList<string>? values)
{
    var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    if (values is null)
    {
        return result;
    }

    foreach (var entry in values)
    {
        if (string.IsNullOrWhiteSpace(entry))
        {
            continue;
        }

        var separatorIndex = entry.IndexOf('=');
        if (separatorIndex <= 0)
        {
            continue;
        }

        var key = entry[..separatorIndex].Trim();
        var value = entry[(separatorIndex + 1)..];
        if (!string.IsNullOrWhiteSpace(key))
        {
            result[key] = value;
        }
    }

    return result;
}

static async Task<string> ReadContainerLogsAsync(IDockerClient client, string containerId, CancellationToken cancellationToken)
{
    var logs = await client.Containers.GetContainerLogsAsync(
        containerId,
        false,
        new ContainerLogsParameters { ShowStdout = true, ShowStderr = true },
        cancellationToken);
    var (stdout, stderr) = await logs.ReadOutputToEndAsync(cancellationToken);
    return $"{stdout}\n{stderr}";
}

static async Task<(long ExitCode, string Output)> RunContainerCommandAsync(
    IDockerClient client,
    string containerId,
    string command,
    CancellationToken cancellationToken)
{
    var exec = await client.Exec.ExecCreateContainerAsync(containerId, new ContainerExecCreateParameters
    {
        AttachStderr = true,
        AttachStdout = true,
        Cmd = new[] { "/bin/sh", "-lc", command }
    }, cancellationToken);

    using var stream = await client.Exec.StartAndAttachContainerExecAsync(exec.ID, false, cancellationToken);
    var (stdout, stderr) = await stream.ReadOutputToEndAsync(cancellationToken);
    var inspect = await client.Exec.InspectContainerExecAsync(exec.ID, cancellationToken);
    return (inspect.ExitCode, $"{stdout}\n{stderr}");
}

static async Task<(long ExitCode, string Output)> RunStandbySqlAsync(
    IDockerClient client,
    string containerId,
    string sql,
    CancellationToken cancellationToken)
{
    var container = await client.Containers.InspectContainerAsync(containerId, cancellationToken);
    var environment = ParseEnvironmentVariables(container.Config?.Env);
    var users = new List<string>();
    // Older restored containers declared POSTGRES_USER=postgres even when the
    // physical cluster belonged to another role. Prefer their managed origin.
    if (container.Config?.Labels?.TryGetValue("pitr.source", out var sourceName) == true &&
        !string.IsNullOrWhiteSpace(sourceName))
    {
        try
        {
            var source = await client.Containers.InspectContainerAsync(sourceName, cancellationToken);
            if (source.Config?.Labels?.TryGetValue("pitr.managed", out var managed) == true && managed == "true")
            {
                var sourceEnvironment = ParseEnvironmentVariables(source.Config.Env);
                users.AddRange(BuildCandidateValues(TryGetEnvironmentValue(sourceEnvironment, "POSTGRES_USER"),
                    TryGetEnvironmentValue(sourceEnvironment, "PGUSER")));
            }
        }
        catch (DockerContainerNotFoundException) { }
    }
    users.AddRange(BuildCandidateValues(TryGetEnvironmentValue(environment, "POSTGRES_USER"),
        TryGetEnvironmentValue(environment, "PGUSER"), "postgres"));
    var databases = BuildCandidateValues(TryGetEnvironmentValue(environment, "POSTGRES_DB"), "postgres", "template1");
    const string credentials = "export PGCONNECT_TIMEOUT=3; " +
        "if [ -z \"${PGPASSWORD:-}\" ]; then " +
        "if [ -n \"${POSTGRES_PASSWORD_FILE:-}\" ]; then PGPASSWORD=$(cat \"$POSTGRES_PASSWORD_FILE\") || exit 1; " +
        "else PGPASSWORD=\"${POSTGRES_PASSWORD:-}\"; fi; export PGPASSWORD; fi; ";
    foreach (var user in users.Distinct(StringComparer.Ordinal))
    foreach (var database in databases)
    {
        var command = $"psql -X -w -v ON_ERROR_STOP=1 -h 127.0.0.1 -p 5432 -U {ShellQuote(user)} -d {ShellQuote(database)} -tA";
        var probe = await RunContainerCommandAsync(client, containerId,
            credentials + $"printf '%s\\n' {ShellQuote("SELECT current_setting('is_superuser');")} | " + command, cancellationToken);
        if (probe.ExitCode != 0 || probe.Output.Trim() != "on") continue;
        // Resolve identity with read-only probes; dispatch the mutation once.
        // stdin lets psql dispatch each statement separately: ALTER SYSTEM is
        // forbidden in the implicit transaction used by a multi-statement -c.
        var result = await RunContainerCommandAsync(client, containerId,
            credentials + $"printf '%s\\n' {ShellQuote(sql + ";")} | " + command, cancellationToken);
        return result.ExitCode == 0 ? result : (result.ExitCode, "postgres_standby.sql_failed");
    }
    return (1, "postgres_standby.admin_identity_unavailable");
}

static async Task<DockerPostgresStandbyStatusResponse> ReadPostgresStandbyStatusAsync(
    IDockerClient client,
    string containerId,
    CancellationToken cancellationToken)
{
    var checkRecovery = await RunStandbySqlAsync(client, containerId, "SELECT pg_is_in_recovery()::text", cancellationToken);
    if (checkRecovery.ExitCode != 0)
    {
        throw new InvalidOperationException($"Falha ao consultar o banco espelho: {checkRecovery.Output.Trim()}");
    }

    var inRecovery = checkRecovery.Output.Trim().StartsWith("t", StringComparison.OrdinalIgnoreCase);
    if (!inRecovery)
    {
        return new DockerPostgresStandbyStatusResponse(false, false, null, null, null, null);
    }

    const string sql = "SELECT pg_is_wal_replay_paused()::text, COALESCE(pg_last_xact_replay_timestamp()::text, ''), COALESCE(pg_last_wal_replay_lsn()::text, ''), COALESCE(current_setting('recovery_min_apply_delay', true), '')";
    var result = await RunStandbySqlAsync(client, containerId, sql, cancellationToken);
    if (result.ExitCode != 0)
    {
        throw new InvalidOperationException($"Falha ao consultar detalhes do banco espelho: {result.Output.Trim()}");
    }

    var parts = result.Output.Trim().Split('|');
    var replayPaused = parts.Length > 0 && parts[0].StartsWith("t", StringComparison.OrdinalIgnoreCase);
    DateTime? lastReplayAt = null;
    if (parts.Length > 1 && DateTime.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var parsedReplay))
    {
        lastReplayAt = parsedReplay;
    }

    var replayLsn = parts.Length > 2 && !string.IsNullOrWhiteSpace(parts[2]) ? parts[2].Trim() : null;
    var applyDelay = parts.Length > 3 && !string.IsNullOrWhiteSpace(parts[3]) ? parts[3].Trim() : null;
    int? lagSeconds = lastReplayAt.HasValue
        ? Math.Max(0, (int)(DateTime.UtcNow - lastReplayAt.Value).TotalSeconds)
        : null;

    return new DockerPostgresStandbyStatusResponse(true, replayPaused, lastReplayAt, replayLsn, applyDelay, lagSeconds);
}

static async Task<bool> WaitForStandbyCatchUpAsync(
    IDockerClient client,
    string containerId,
    TimeSpan timeout,
    CancellationToken cancellationToken)
{
    var deadline = DateTime.UtcNow.Add(timeout);
    string? lastSeen = null;
    var stableSince = DateTime.UtcNow;

    while (DateTime.UtcNow < deadline)
    {
        var result = await RunStandbySqlAsync(
            client,
            containerId,
            "SELECT COALESCE(pg_last_wal_replay_lsn()::text, ''), pg_is_in_recovery()::text",
            cancellationToken);
        if (result.ExitCode != 0)
        {
            await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
            continue;
        }

        var parts = result.Output.Trim().Split('|');
        var lsn = parts.Length > 0 ? parts[0].Trim() : string.Empty;
        var inRecovery = parts.Length <= 1 || parts[1].Equals("t", StringComparison.OrdinalIgnoreCase);
        if (!inRecovery)
        {
            return true;
        }

        if (!string.Equals(lsn, lastSeen, StringComparison.Ordinal))
        {
            lastSeen = lsn;
            stableSince = DateTime.UtcNow;
        }
        else if (DateTime.UtcNow - stableSince >= TimeSpan.FromSeconds(20) && !string.IsNullOrWhiteSpace(lsn))
        {
            return true;
        }

        await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
    }

    return false;
}

static async Task<(long ExitCode, string Output)> CopyCurrentDatabaseAsync(
    IDockerClient client,
    string backupRuntimeImage,
    string? backupRuntimeNetwork,
    string targetHost,
    string targetUsername,
    string targetDatabase,
    string targetPassword,
    List<string> sourceEnv,
    CancellationToken cancellationToken)
{
    var createTargetDatabase = targetDatabase.Equals("postgres", StringComparison.OrdinalIgnoreCase)
        ? "true"
        : $"PGPASSWORD={ShellQuote(targetPassword)} createdb -h {ShellQuote(targetHost)} -p 5432 -U {ShellQuote(targetUsername)} {ShellQuote(targetDatabase)}";
    var command =
        $"{createTargetDatabase} && " +
        "pg_dump -h \"$PGHOST\" -p \"$PGPORT\" -U \"$PGUSER\" -d \"$PGDATABASE\" --no-owner --no-acl > /tmp/current-branch.sql && " +
        $"PGPASSWORD={ShellQuote(targetPassword)} psql -v ON_ERROR_STOP=1 -h {ShellQuote(targetHost)} -p 5432 -U {ShellQuote(targetUsername)} -d {ShellQuote(targetDatabase)} -f /tmp/current-branch.sql";

    var create = await client.Containers.CreateContainerAsync(new CreateContainerParameters
    {
        Image = backupRuntimeImage,
        Name = $"db-pitr-current-copy-{Guid.NewGuid():N}",
        Env = sourceEnv,
        Entrypoint = new[] { "/bin/sh", "-lc" },
        Cmd = new[] { command },
        HostConfig = new HostConfig
        {
            AutoRemove = false,
            NetworkMode = string.IsNullOrWhiteSpace(backupRuntimeNetwork) ? null : backupRuntimeNetwork,
            ExtraHosts = new List<string> { "host.docker.internal:host-gateway" }
        },
        Labels = new Dictionary<string, string>
        {
            ["pitr.managed"] = "true",
            ["pitr.role"] = "current-copy-runtime"
        }
    }, cancellationToken);

    try
    {
        await client.Containers.StartContainerAsync(create.ID, new ContainerStartParameters(), cancellationToken);
        var wait = await client.Containers.WaitContainerAsync(create.ID, cancellationToken);
        var logs = await client.Containers.GetContainerLogsAsync(
            create.ID,
            false,
            new ContainerLogsParameters { ShowStdout = true, ShowStderr = true },
            cancellationToken);
        var (stdout, stderr) = await logs.ReadOutputToEndAsync(cancellationToken);
        return ((long)wait.StatusCode, $"{stdout}\n{stderr}");
    }
    finally
    {
        await client.Containers.RemoveContainerAsync(create.ID, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, CancellationToken.None);
    }
}

static async Task<(long ExitCode, string Output)> ConfigurePostgresBranchAsync(
    IDockerClient client,
    string containerId,
    string? sourceDatabaseName,
    string databaseName,
    string adminUsername,
    string username,
    string password,
    bool configureArchive,
    CancellationToken cancellationToken)
{
    var sourceDatabase = string.IsNullOrWhiteSpace(sourceDatabaseName) ? "postgres" : sourceDatabaseName.Trim();
    var shellSteps = new List<string>();
    var sqlCommands = new List<string>();

    if (configureArchive)
    {
        sqlCommands.Add("ALTER SYSTEM SET archive_mode = 'on';");
        sqlCommands.Add("ALTER SYSTEM SET archive_command = '/usr/local/bin/wal-push-wrapper.sh %p';");
    }

    sqlCommands.Add("CREATE EXTENSION IF NOT EXISTS pg_stat_statements;");
    sqlCommands.Add("""
DO $verify_query_performance$
BEGIN
    IF position('pg_stat_statements' IN current_setting('shared_preload_libraries')) = 0
       OR NOT EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'pg_stat_statements') THEN
        RAISE EXCEPTION 'pg_stat_statements was not configured for the provisioned database';
    END IF;
END
$verify_query_performance$;
""");

    if (!databaseName.Equals(sourceDatabase, StringComparison.OrdinalIgnoreCase))
    {
        var existsCheck = $"PGPASSWORD={ShellQuote(password)} psql -v ON_ERROR_STOP=1 -h 127.0.0.1 -p 5432 -U {ShellQuote(adminUsername)} -d {ShellQuote(sourceDatabase)} -tAc {ShellQuote($"SELECT 1 FROM pg_database WHERE datname = {PgQuoteLiteral(databaseName)}")}";
        var createDatabase = $"PGPASSWORD={ShellQuote(password)} createdb -h 127.0.0.1 -p 5432 -U {ShellQuote(adminUsername)} -T {ShellQuote(sourceDatabase)} {ShellQuote(databaseName)}";
        shellSteps.Add($"if ! {existsCheck} | grep -q 1; then {createDatabase}; fi");
    }

    if (!username.Equals("postgres", StringComparison.OrdinalIgnoreCase))
    {
        sqlCommands.Add($"""
DO $do$
BEGIN
    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = {PgQuoteLiteral(username)}) THEN
        CREATE ROLE {PgQuoteIdentifier(username)} SUPERUSER LOGIN PASSWORD {PgQuoteLiteral(password)};
    ELSE
        ALTER ROLE {PgQuoteIdentifier(username)} WITH SUPERUSER LOGIN PASSWORD {PgQuoteLiteral(password)};
    END IF;
END
$do$;
GRANT ALL PRIVILEGES ON DATABASE {PgQuoteIdentifier(databaseName)} TO {PgQuoteIdentifier(username)};
GRANT pg_read_all_data TO {PgQuoteIdentifier(username)};
GRANT pg_write_all_data TO {PgQuoteIdentifier(username)};
""");
    }
    else
    {
        sqlCommands.Add($"ALTER ROLE postgres WITH PASSWORD {PgQuoteLiteral(password)};");
    }

    sqlCommands.Add($"""
DO $grant$
DECLARE
    schema_name text;
    role_name text;
    object_record record;
BEGIN
    FOR role_name IN
        SELECT rolname
        FROM pg_roles
        WHERE rolname <> {PgQuoteLiteral(username)}
          AND rolname <> 'postgres'
          AND rolname NOT LIKE 'pg_%'
    LOOP
        BEGIN
            EXECUTE format('REASSIGN OWNED BY %I TO %I', role_name, {PgQuoteLiteral(username)});
        EXCEPTION WHEN OTHERS THEN
            RAISE NOTICE 'Could not reassign objects from role %: %', role_name, SQLERRM;
        END;
    END LOOP;

    FOR schema_name IN
        SELECT nspname
        FROM pg_namespace
        WHERE nspname NOT IN ('pg_catalog', 'information_schema')
          AND nspname NOT LIKE 'pg_toast%'
    LOOP
        BEGIN
            EXECUTE format('ALTER SCHEMA %I OWNER TO %I', schema_name, {PgQuoteLiteral(username)});
        EXCEPTION WHEN OTHERS THEN
            RAISE NOTICE 'Could not change owner of schema %: %', schema_name, SQLERRM;
        END;

        EXECUTE format('GRANT USAGE, CREATE ON SCHEMA %I TO %I', schema_name, {PgQuoteLiteral(username)});
        EXECUTE format('GRANT ALL PRIVILEGES ON ALL TABLES IN SCHEMA %I TO %I', schema_name, {PgQuoteLiteral(username)});
        EXECUTE format('GRANT ALL PRIVILEGES ON ALL SEQUENCES IN SCHEMA %I TO %I', schema_name, {PgQuoteLiteral(username)});
        EXECUTE format('GRANT ALL PRIVILEGES ON ALL FUNCTIONS IN SCHEMA %I TO %I', schema_name, {PgQuoteLiteral(username)});
        EXECUTE format('ALTER DEFAULT PRIVILEGES IN SCHEMA %I GRANT ALL PRIVILEGES ON TABLES TO %I', schema_name, {PgQuoteLiteral(username)});
        EXECUTE format('ALTER DEFAULT PRIVILEGES IN SCHEMA %I GRANT ALL PRIVILEGES ON SEQUENCES TO %I', schema_name, {PgQuoteLiteral(username)});
        EXECUTE format('ALTER DEFAULT PRIVILEGES IN SCHEMA %I GRANT ALL PRIVILEGES ON FUNCTIONS TO %I', schema_name, {PgQuoteLiteral(username)});
    END LOOP;

    FOR object_record IN
        SELECT n.nspname, c.relname, c.relkind
        FROM pg_class c
        JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE n.nspname NOT IN ('pg_catalog', 'information_schema')
          AND n.nspname NOT LIKE 'pg_toast%'
          AND c.relkind IN ('r', 'p', 'v', 'm', 'S', 'f')
    LOOP
        BEGIN
            EXECUTE format(
                'ALTER %s %I.%I OWNER TO %I',
                CASE object_record.relkind
                    WHEN 'S' THEN 'SEQUENCE'
                    WHEN 'v' THEN 'VIEW'
                    WHEN 'm' THEN 'MATERIALIZED VIEW'
                    WHEN 'f' THEN 'FOREIGN TABLE'
                    ELSE 'TABLE'
                END,
                object_record.nspname,
                object_record.relname,
                {PgQuoteLiteral(username)});
        EXCEPTION WHEN OTHERS THEN
            RAISE NOTICE 'Could not change owner of relation %.%: %', object_record.nspname, object_record.relname, SQLERRM;
        END;
    END LOOP;

    FOR object_record IN
        SELECT n.nspname, p.proname, pg_get_function_identity_arguments(p.oid) AS args
        FROM pg_proc p
        JOIN pg_namespace n ON n.oid = p.pronamespace
        WHERE n.nspname NOT IN ('pg_catalog', 'information_schema')
          AND n.nspname NOT LIKE 'pg_toast%'
    LOOP
        BEGIN
            EXECUTE format(
                'ALTER FUNCTION %I.%I(%s) OWNER TO %I',
                object_record.nspname,
                object_record.proname,
                object_record.args,
                {PgQuoteLiteral(username)});
        EXCEPTION WHEN OTHERS THEN
            RAISE NOTICE 'Could not change owner of function %.%: %', object_record.nspname, object_record.proname, SQLERRM;
        END;
    END LOOP;
END
$grant$;
""");

    sqlCommands.Add($"""
DO $verify$
DECLARE
    denied_table record;
BEGIN
    SELECT n.nspname, c.relname
    INTO denied_table
    FROM pg_class c
    JOIN pg_namespace n ON n.oid = c.relnamespace
    WHERE n.nspname NOT IN ('pg_catalog', 'information_schema')
      AND n.nspname NOT LIKE 'pg_toast%'
      AND c.relkind IN ('r', 'p', 'v', 'm', 'f')
      AND NOT has_table_privilege({PgQuoteLiteral(username)}, c.oid, 'SELECT')
    LIMIT 1;

    IF denied_table IS NOT NULL THEN
        RAISE EXCEPTION 'Branch user {username} still has no SELECT privilege on %.%', denied_table.nspname, denied_table.relname;
    END IF;
END
$verify$;
""");

    if (shellSteps.Count == 0 && sqlCommands.Count == 0)
    {
        return (0, string.Empty);
    }

    shellSteps.AddRange(sqlCommands.Select(sql => $"PGPASSWORD={ShellQuote(password)} psql -v ON_ERROR_STOP=1 -h 127.0.0.1 -p 5432 -U {ShellQuote(adminUsername)} -d {ShellQuote(databaseName)} -c {ShellQuote(sql)}"));
    var shellCommand = string.Join(" && ", shellSteps);
    var exec = await client.Exec.ExecCreateContainerAsync(containerId, new ContainerExecCreateParameters
    {
        AttachStderr = true,
        AttachStdout = true,
        Cmd = new[] { "/bin/sh", "-lc", shellCommand }
    }, cancellationToken);

    using var stream = await client.Exec.StartAndAttachContainerExecAsync(exec.ID, false, cancellationToken);
    var (stdout, stderr) = await stream.ReadOutputToEndAsync(cancellationToken);
    var inspect = await client.Exec.InspectContainerExecAsync(exec.ID, cancellationToken);
    return (inspect.ExitCode, $"{stdout}\n{stderr}");
}

static string PgQuoteIdentifier(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";

static string PgQuoteLiteral(string value) => "'" + value.Replace("'", "''") + "'";

static string BuildCloneWalPrefix(string sourcePrefix, string sourceContainer, string cloneName)
{
    if (string.IsNullOrWhiteSpace(sourcePrefix))
    {
        return sourcePrefix;
    }

    if (!string.IsNullOrWhiteSpace(sourceContainer))
    {
        if (sourcePrefix.EndsWith($"/{sourceContainer}", StringComparison.OrdinalIgnoreCase))
        {
            return sourcePrefix[..^sourceContainer.Length] + cloneName;
        }

        if (sourcePrefix.Contains($"/{sourceContainer}/", StringComparison.OrdinalIgnoreCase))
        {
            return Regex.Replace(sourcePrefix, $"/{Regex.Escape(sourceContainer)}/", $"/{cloneName}/", RegexOptions.IgnoreCase);
        }
    }

    var lastSlash = sourcePrefix.LastIndexOf('/');
    if (lastSlash >= 0 && lastSlash < sourcePrefix.Length - 1)
    {
        return sourcePrefix[..(lastSlash + 1)] + cloneName;
    }

    return cloneName;
}

static string BuildPostgresImageTag(string major, string prefix) => $"{prefix}:{major}-alpine";

static async Task<HashSet<int>> GetLocalPostgresMajorsAsync(
    IDockerClient client,
    string runtimeImagePrefix,
    CancellationToken cancellationToken)
{
    var images = await client.Images.ListImagesAsync(new ImagesListParameters { All = true }, cancellationToken);
    var pattern = $"^{Regex.Escape(runtimeImagePrefix)}:(?<major>[1-9]\\d*)-alpine$";

    return images
        .SelectMany(image => image.RepoTags ?? Array.Empty<string>())
        .Select(tag => Regex.Match(tag, pattern, RegexOptions.IgnoreCase))
        .Where(match => match.Success && int.TryParse(match.Groups["major"].Value, out var major) && major is >= 10 and <= 99)
        .Select(match => int.Parse(match.Groups["major"].Value))
        .ToHashSet();
}

static async Task<IReadOnlyCollection<int>> GetOfficialPostgresMajorsAsync(
    IHttpClientFactory httpClientFactory,
    CancellationToken cancellationToken)
{
    if (PostgresOfficialVersionsCache.TryGet(out var cachedMajors))
    {
        return cachedMajors;
    }

    await PostgresOfficialVersionsCache.Lock.WaitAsync(cancellationToken);
    try
    {
        if (PostgresOfficialVersionsCache.TryGet(out cachedMajors))
        {
            return cachedMajors;
        }

        using var client = httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(15);

        using var response = await client.GetAsync(
            "https://hub.docker.com/v2/namespaces/library/repositories/postgres/tags?page_size=100",
            cancellationToken);
        response.EnsureSuccessStatusCode();
        var page = await response.Content.ReadFromJsonAsync<DockerHubTagsPage>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("O Docker Hub retornou uma lista de tags vazia.");

        var majors = new HashSet<int>();
        foreach (var tag in page.Results)
        {
            var match = Regex.Match(tag.Name, @"^(?<major>[1-9]\d*)-alpine$", RegexOptions.IgnoreCase);
            if (match.Success && int.TryParse(match.Groups["major"].Value, out var major) && major is >= 10 and <= 99)
            {
                majors.Add(major);
            }
        }

        PostgresOfficialVersionsCache.Set(majors);
        return majors;
    }
    finally
    {
        PostgresOfficialVersionsCache.Lock.Release();
    }
}

static async Task<int> ResolveLatestPostgresMajorAsync(
    IDockerClient client,
    IHttpClientFactory httpClientFactory,
    string runtimeImagePrefix,
    CancellationToken cancellationToken)
{
    try
    {
        var officialMajors = await GetOfficialPostgresMajorsAsync(httpClientFactory, cancellationToken);
        if (officialMajors.Count > 0)
        {
            return officialMajors.Max();
        }
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
    {
        Console.WriteLine($"[WARN] Não foi possível consultar a major mais recente do PostgreSQL. Tentando runtimes locais. {ex.Message}");
    }

    var localMajors = await GetLocalPostgresMajorsAsync(client, runtimeImagePrefix, cancellationToken);
    if (localMajors.Count > 0)
    {
        return localMajors.Max();
    }

    throw new InvalidOperationException(
        "Não foi possível descobrir uma versão PostgreSQL estável. Verifique o acesso ao Docker Hub ou carregue uma imagem runtime local.");
}

static string? ResolvePostgresMajor(string? value)
{
    if (string.IsNullOrWhiteSpace(value))
    {
        return null;
    }

    var patterns = new[]
    {
        @"PostgreSQL[^\d]*(?<major>\d{1,2})",
        @"(?<=:)(?<major>\d{1,2})(?:\.\d+)?",
        @"^(?<major>\d{1,2})(?:\.\d+)?"
    };

    foreach (var pattern in patterns)
    {
        var match = Regex.Match(value, pattern, RegexOptions.IgnoreCase);
        if (match.Success)
        {
            return match.Groups["major"].Value;
        }
    }

    return null;
}

static async Task<string?> ResolvePostgresMajorAsync(
    IDockerClient client,
    string? containerName,
    string? imageName,
    Dictionary<string, string> environment,
    CancellationToken cancellationToken)
{
    if (!string.IsNullOrWhiteSpace(containerName))
    {
        try
        {
            var exec = await client.Exec.ExecCreateContainerAsync(containerName, new ContainerExecCreateParameters
            {
                AttachStderr = true,
                AttachStdout = true,
                Cmd = new[] { "/bin/sh", "-lc", "postgres --version 2>/dev/null || postgres -V 2>/dev/null || psql --version 2>/dev/null" },
                User = "root"
            }, cancellationToken);

            using var stream = await client.Exec.StartAndAttachContainerExecAsync(exec.ID, false, cancellationToken);
            var (stdout, stderr) = await stream.ReadOutputToEndAsync(cancellationToken);
            var inspect = await client.Exec.InspectContainerExecAsync(exec.ID, cancellationToken);
            if (inspect.ExitCode == 0)
            {
                var runtimeMajor = ResolvePostgresMajor($"{stdout}\n{stderr}");
                if (!string.IsNullOrWhiteSpace(runtimeMajor))
                {
                    return runtimeMajor;
                }
            }
        }
        catch
        {
            // Fallback para imagem/configuração abaixo.
        }
    }

    var imageMajor = ResolvePostgresMajor(imageName);
    if (!string.IsNullOrWhiteSpace(imageMajor))
    {
        return imageMajor;
    }

    if (environment.TryGetValue("POSTGRES_VERSION", out var envVersion))
    {
        return ResolvePostgresMajor(envVersion);
    }

    return null;
}

static bool FixedTimeEquals(string expected, string provided)
{
    var expectedBytes = Encoding.UTF8.GetBytes(expected);
    var providedBytes = Encoding.UTF8.GetBytes(provided);
    return expectedBytes.Length == providedBytes.Length && CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
}

static string[] BuildPostgresCommand(string? computeProfile, bool isClean, bool archiveEnabled, bool keepStandby = false)
{
    if (archiveEnabled && !keepStandby)
    {
        return new[]
        {
            "postgres",
            "-c", "archive_mode=on",
            "-c", "archive_command=/usr/local/bin/wal-push-wrapper.sh %p",
            "-c", "shared_preload_libraries=pg_stat_statements"
        };
    }

    if (!archiveEnabled && !keepStandby)
    {
        // A restored data directory brings the source's ALTER SYSTEM archive settings in
        // postgresql.auto.conf; the command line overrides them so the clone uploads nothing.
        return new[]
        {
            "postgres",
            "-c", "archive_mode=off",
            "-c", "shared_preload_libraries=pg_stat_statements"
        };
    }

    return new[]
    {
        "postgres",
        "-c", "shared_preload_libraries=pg_stat_statements"
    };
}

static async Task<string> ResolveContainerRealNameAsync(IDockerClient client, string inputName)
{
    if (string.IsNullOrWhiteSpace(inputName)) return inputName;

    if (inputName.StartsWith("dunckops-db-", StringComparison.OrdinalIgnoreCase) || 
        inputName.Equals("client-postgres-container", StringComparison.OrdinalIgnoreCase))
    {
        return inputName;
    }

    if (await ContainerExistsAsync(client, inputName, CancellationToken.None))
    {
        return inputName;
    }

    if (inputName.Equals("postgres-demo", StringComparison.OrdinalIgnoreCase) &&
        await ContainerExistsAsync(client, "dunckops-postgres-demo", CancellationToken.None))
    {
        return "dunckops-postgres-demo";
    }

    var prefixed = $"dunckops-db-{inputName}";
    if (await ContainerExistsAsync(client, prefixed, CancellationToken.None))
    {
        return prefixed;
    }

    return inputName;
}

static string NormalizeComputeProfile(string? value)
{
    return value?.Trim().ToLowerInvariant() switch
    {
        "production" => "production",
        "standard" => "standard",
        _ => "light"
    };
}

static string ResolveComputeProfile(string? requestedProfile, IList<string>? sourceCommand)
{
    var normalizedRequested = requestedProfile?.Trim().ToLowerInvariant();
    if (normalizedRequested is "production" or "standard" or "light")
    {
        return normalizedRequested;
    }

    var inferred = InferComputeProfileFromCommand(sourceCommand);
    return inferred ?? "light";
}

static string? InferComputeProfileFromCommand(IList<string>? command)
{
    if (command is null || command.Count == 0)
    {
        return null;
    }

    var flattened = string.Join(' ', command).ToLowerInvariant();

    if (flattened.Contains("max_connections=100") || flattened.Contains("shared_buffers=128mb"))
    {
        return "production";
    }

    if (flattened.Contains("max_connections=50") || flattened.Contains("shared_buffers=64mb"))
    {
        return "standard";
    }

    if (flattened.Contains("max_connections=20") || flattened.Contains("shared_buffers=32mb"))
    {
        return "light";
    }

    return null;
}

public sealed record BackupRuntimeRunRequest(string Command, Dictionary<string, string> Environment);
public sealed record BackupRuntimeRunResponse(int ExitCode, string StdOut, string StdErr);
public sealed record BackupRuntimeStatusResponse(bool Available, string Image, string Message);
public sealed record PostgresRuntimeVersionResponse(int Major, bool IsLatest, bool IsAvailableLocally);
public sealed record DockerHubTag(string Name);
public sealed record DockerHubTagsPage(IReadOnlyList<DockerHubTag> Results, string? Next);
public sealed record WalArchiveRequest(string SourceContainer, string WalFile, Dictionary<string, string> Environment);
public sealed record DockerPostgresCloneRequest(string SourceContainer, string CloneName, string BackupName, string? RecoveryTargetTime, string? SourceDatabaseName, string? DatabaseName, string? Username, string? Password, string? SourceMode, string? ComputeProfile, Dictionary<string, string> Environment, bool DisableArchive = false, bool KeepStandby = false, string? ApplyDelay = null, Guid? CompanyId = null);
public sealed record LocalBackupPurgeRequest(string? Path);
// Bump when the PostgreSQL runtime Dockerfile or wal-push wrapper change: existing local images are rebuilt on next use.
static class PostgresRuntimeTemplate { public const string Version = "2"; }
public sealed record DockerPostgresStandbyDelayRequest(string? ApplyDelay);
public sealed record DockerPostgresStandbyPromoteRequest(string? RecoveryTargetTime, bool CatchUp = false);
public sealed record DockerPostgresStandbyStatusResponse(bool InRecovery, bool ReplayPaused, DateTime? LastReplayAt, string? ReplayLsn, string? ApplyDelay, int? LagSeconds);
public sealed record DockerPostgresCloneResponse(string ContainerName, string VolumeName, int HostPort, string Logs, string? BindAddress = null);
public sealed record ContainerExecRequest(string[] Command, string? User = null);
public sealed record ContainerExecResponse(int ExitCode, string StdOut, string StdErr);
public sealed record PostgresImportConnection(string Host, int Port, string Database, string Username, string Password);
public sealed record PostgresImportPreflightResponse(
    int ServerMajor,
    string ServerVersion,
    string Encoding,
    IReadOnlyList<string> Extensions,
    bool RequiresVersionUpgrade = false,
    int RecommendedTargetMajor = 0);
public sealed record DockerPostgresImportRequest(PostgresImportConnection Source, PostgresImportConnection Target, int ServerMajor, IReadOnlyList<string> RequiredExtensions, string? TargetContainer = null);
public sealed record CreateEngineInstanceRequest(string Engine, string Name, string? Version, string? DatabaseName, string? Username, string? Password, Guid CompanyId, string? SourceConnectionString = null,
    Guid? OperationId = null, Guid? ProjectId = null)
{ public override string ToString() => nameof(CreateEngineInstanceRequest); }

public static class PostgresRuntimeImageBuildCoordinator
{
    public static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks = new(StringComparer.OrdinalIgnoreCase);
}

public static class PostgresOfficialVersionsCache
{
    public static readonly SemaphoreSlim Lock = new(1, 1);
    private static IReadOnlyCollection<int>? _majors;
    private static DateTime _expiresAt;

    public static bool TryGet(out IReadOnlyCollection<int> majors)
    {
        if (_majors is not null && _expiresAt > DateTime.UtcNow)
        {
            majors = _majors;
            return true;
        }

        majors = Array.Empty<int>();
        return false;
    }

    public static void Set(IReadOnlyCollection<int> majors)
    {
        _majors = majors;
        _expiresAt = DateTime.UtcNow.AddMinutes(15);
    }
}
