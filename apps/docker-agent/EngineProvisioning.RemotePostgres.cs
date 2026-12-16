using Docker.DotNet;
using Docker.DotNet.Models;
using Microsoft.AspNetCore.Mvc;
using System.Text;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Text.Json;

internal static partial class EngineProvisioning
{
    internal sealed record RemotePostgresRequest(Guid CompanyId, Guid ProjectId, Guid ServerId, Guid BindingId,
        Guid AgentInstanceId, Guid OperationId, string Name, string Image, string Major, string Password, bool IncludeSchema = false)
    {
        public override string ToString() => nameof(RemotePostgresRequest);
    }
    private sealed record RemotePostgresAgentProof(Guid OperationId, string ContainerId, int Port, string Major, JsonElement? Inspection);
    private static readonly SemaphoreSlim RemotePostgresGate = new(1, 1);
    // Fixed SQL only: no user SQL, relation contents, arbitrary connection strings, or command interpolation.
    private const string RemotePostgresInspectionSql = "BEGIN READ ONLY; SET LOCAL statement_timeout = '3s'; " +
        "WITH namespaces AS (SELECT n.oid, n.nspname FROM pg_catalog.pg_namespace n " +
        "WHERE n.nspname !~ '^pg_' AND n.nspname <> 'information_schema' ORDER BY n.nspname LIMIT 101), " +
        "items AS (SELECT n.nspname AS name, (SELECT count(*)::int FROM pg_catalog.pg_class c " +
        "WHERE c.relnamespace = n.oid AND c.relkind IN ('r','p','f')) AS \"tableCount\" " +
        "FROM namespaces n ORDER BY n.nspname LIMIT 100) " +
        "SELECT json_build_object('database', current_database(), 'user', current_user, " +
        "'version', current_setting('server_version'), 'schemas', COALESCE((SELECT json_agg(items) FROM items), '[]'::json), " +
        "'truncated', (SELECT count(*) > 100 FROM namespaces)); COMMIT;";
    private const string RemotePostgresBootstrap = "set -eu; if [ ! -s /var/lib/postgresql/data/PG_VERSION ]; then " +
        "umask 077; IFS= read -r encoded; printf '%s' \"$encoded\" | base64 -d > /run/remote-postgres/password; unset encoded; " +
        "chown postgres:postgres /run/remote-postgres /run/remote-postgres/password; " +
        "else unset POSTGRES_PASSWORD_FILE; fi; exec /usr/local/bin/docker-entrypoint.sh postgres";

    internal sealed record RemotePostgresSeedRequest(RemotePostgresRequest Source);

    internal static void MapRemotePostgres(WebApplication app)
    {
        app.MapPost("/api/remote-postgres/create", (RemotePostgresRequest r, IDockerClient d, IConfiguration cfg, CancellationToken ct) =>
            RemotePostgresAsync(r, d, cfg, false, ct)).WithMetadata(new RequestSizeLimitAttribute(4096));
        app.MapPost("/api/remote-postgres/inspect", (RemotePostgresRequest r, IDockerClient d, IConfiguration cfg, CancellationToken ct) =>
            RemotePostgresAsync(r, d, cfg, true, ct)).WithMetadata(new RequestSizeLimitAttribute(4096));
        app.MapPost("/api/remote-postgres/seed", (RemotePostgresSeedRequest r, IDockerClient d, IConfiguration cfg, CancellationToken ct) =>
            RemotePostgresSeedAsync(r, d, cfg, ct)).WithMetadata(new RequestSizeLimitAttribute(4096));
        app.MapPost("/api/remote-postgres/fixture", (RemotePostgresSeedRequest r, IDockerClient d, IConfiguration cfg, CancellationToken ct) =>
            RemotePostgresInspectFixtureAsync(r, d, cfg, ct)).WithMetadata(new RequestSizeLimitAttribute(4096));
        MapRemotePostgresBackups(app);
        MapRemotePostgresRestores(app);
        MapRemotePostgresProtection(app);
        MapRemotePostgresRecovery(app);
    }

    private static async Task<IResult> RemotePostgresAsync(RemotePostgresRequest r, IDockerClient d,
        IConfiguration cfg, bool inspectOnly, CancellationToken requestCt)
    {
        if (cfg["AGENT_KEY_FILE"] != AgentKeyFile.ExpectedPath ||
            !Guid.TryParse(cfg["AGENT_INSTANCE_ID"], out var identity) || identity != r.AgentInstanceId ||
            identity == Guid.Empty || r.CompanyId == Guid.Empty || r.ProjectId == Guid.Empty || r.ServerId == Guid.Empty ||
            r.BindingId == Guid.Empty || r.OperationId == Guid.Empty ||
            !Regex.IsMatch(r.Name ?? "", @"\A[a-z][a-z0-9_]{0,62}\z") ||
            !Regex.IsMatch(r.Password ?? "", @"\A[0-9A-F]{64}\z") ||
            !Regex.IsMatch(r.Image ?? "", @"\A(?:docker.io/library/)?postgres@sha256:[0-9a-f]{64}\z") || r.Major is not ("16" or "17") ||
            (r.IncludeSchema && !inspectOnly))
            return Results.Json(new { code = "remote_postgres.invalid_target" }, statusCode: 400);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(requestCt);
        deadline.CancelAfter(TimeSpan.FromSeconds(inspectOnly ? 25 : 85));
        var ct = deadline.Token;
        if (!await RemotePostgresGate.WaitAsync(0, ct))
            return Results.Json(new { code = "remote_postgres.busy" }, statusCode: 409);
        try
        {
            // Local-only resolution; neither endpoint may pull or silently select another image.
            var image = await d.Images.InspectImageAsync(r.Image, ct);
            if (image.Os != "linux" || image.Architecture != "amd64" ||
                image.Config.Env?.Contains("PG_MAJOR=" + r.Major) != true ||
                image.Config.Volumes?.Count != 1 || !image.Config.Volumes.ContainsKey("/var/lib/postgresql/data"))
                throw new InvalidOperationException();
            var name = "dunckops-pg-" + r.OperationId.ToString("N");
            var data = name + "-data";
            var labels = new Dictionary<string, string>
            {
                ["pitr.managed"] = "true", ["pitr.engine"] = "postgresql", ["dunckops.remote-postgres-protocol"] = "1",
                ["pitr.company-id"] = r.CompanyId.ToString("D"), ["pitr.project-id"] = r.ProjectId.ToString("D"),
                ["dunckops.server-id"] = r.ServerId.ToString("D"), ["dunckops.binding-id"] = r.BindingId.ToString("D"),
                ["dunckops.agent-instance-id"] = r.AgentInstanceId.ToString("D"), ["pitr.provision-operation"] = r.OperationId.ToString("D"),
                ["dunckops.postgres-name"] = r.Name!, ["dunckops.postgres-image"] = r.Image!
            };
            if (!inspectOnly)
            {
                // A prior volume is evidence of a partial/old execution, never permission to retry.
                var volumes = await d.Volumes.ListAsync(new(), ct);
                if (volumes.Volumes?.Any(x => x.Name == data) == true) throw new InvalidOperationException();
                var containers = await d.Containers.ListContainersAsync(new() { All = true }, ct);
                if (containers.Any(x => x.Names.Contains("/" + name))) throw new InvalidOperationException();
                await d.Volumes.CreateAsync(new() { Name = data, Driver = "local", Labels = labels }, ct);
                var created = await d.Containers.CreateContainerAsync(new()
                {
                    Name = name, Image = image.ID, Labels = labels,
                    Env = ["POSTGRES_USER=postgres", "POSTGRES_DB=" + r.Name,
                        "POSTGRES_PASSWORD_FILE=/run/remote-postgres/password", "POSTGRES_INITDB_ARGS=--auth-host=scram-sha-256"],
                    Entrypoint = ["/bin/sh", "-c", RemotePostgresBootstrap], Cmd = [],
                    OpenStdin = true, StdinOnce = true, AttachStdin = true,
                    ExposedPorts = new Dictionary<string, EmptyStruct> { ["5432/tcp"] = default },
                    HostConfig = new()
                    {
                        NetworkMode = "bridge", RestartPolicy = new() { Name = RestartPolicyKind.UnlessStopped },
                        SecurityOpt = ["no-new-privileges:true"], LogConfig = new() { Type = "none" },
                        Tmpfs = new Dictionary<string, string> { ["/run/remote-postgres"] = "rw,noexec,nosuid,size=1m,mode=0700" },
                        Mounts = [new() { Type = "volume", Source = data, Target = "/var/lib/postgresql/data", VolumeOptions = new() { NoCopy = true } }],
                        PortBindings = new Dictionary<string, IList<PortBinding>> { ["5432/tcp"] = [new() { HostIP = "127.0.0.1", HostPort = "" }] }
                    }
                }, ct);
                if (!await StartProtectedTargetAsync(d, created.ID, r.Password!, ct)) throw new InvalidOperationException();
            }
            var container = await d.Containers.InspectContainerAsync(name, ct);
            if (container.Name != "/" + name || container.Image != image.ID || !container.State.Running ||
                container.State.Paused || container.State.Restarting || container.HostConfig.Privileged ||
                container.HostConfig.NetworkMode != "bridge" ||
                container.Mounts.Count(x => x.Type == "volume") != 1 ||
                !container.Mounts.Any(x => x.Type == "volume" && x.Name == data && x.Destination == "/var/lib/postgresql/data" && x.RW) ||
                container.Mounts.Any(x => x.Type != "volume" && !(x.Type == "tmpfs" && x.Destination == "/run/remote-postgres")) ||
                labels.Any(x => !container.Config.Labels.TryGetValue(x.Key, out var value) || value != x.Value))
                throw new InvalidOperationException();
            var volume = await d.Volumes.InspectAsync(data, ct);
            if (volume.Driver != "local" || volume.Options?.Count > 0 ||
                labels.Any(x => volume.Labels is null || !volume.Labels.TryGetValue(x.Key, out var value) || value != x.Value))
                throw new InvalidOperationException();
            if (container.NetworkSettings.Ports.Count != 1 ||
                !container.NetworkSettings.Ports.TryGetValue("5432/tcp", out var bindings) || bindings.Count != 1 ||
                bindings[0].HostIP != "127.0.0.1" || !int.TryParse(bindings[0].HostPort, out var port) || port is < 1 or > 65535)
                throw new InvalidOperationException();
            // Only read-only SQL may be repeated while initdb starts. No create/start/cleanup retry.
            var readyBy = DateTime.UtcNow.AddSeconds(inspectOnly ? 5 : 60);
            do
            {
                if (await VerifyRemotePostgresAsync(d, container.ID, r, ct))
                {
                    JsonElement? inspection = null;
                    if (r.IncludeSchema)
                    {
                        var result = await RunRemotePostgresSqlAsync(d, container.ID, r, RemotePostgresInspectionSql, ct);
                        if (result is null || result.Length > 16384) throw new InvalidOperationException();
                        using var json = JsonDocument.Parse(result, new() { MaxDepth = 6 });
                        inspection = json.RootElement.Clone();
                    }
                    return Results.Ok(new RemotePostgresAgentProof(r.OperationId, container.ID, port, r.Major, inspection));
                }
                if (DateTime.UtcNow >= readyBy) break;
                await Task.Delay(500, ct);
            } while (true);
            throw new InvalidOperationException();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Preserve every partial resource. Caller must reconcile; never infer failure from absence alone.
            return Results.Json(new { code = "remote_postgres.reconciliation_required" }, statusCode: 409);
        }
        finally { RemotePostgresGate.Release(); }
    }

    private static async Task<bool> VerifyRemotePostgresAsync(IDockerClient d, string id, RemotePostgresRequest r, CancellationToken ct)
    {
        var output = await RunRemotePostgresSqlAsync(d, id, r,
            "SELECT current_database() || ':' || current_setting('server_version_num');", ct);
        var pieces = output?.Trim().Split(':');
        return pieces is { Length: 2 } && pieces[0] == r.Name &&
            int.TryParse(pieces[1], out var version) && (version / 10000).ToString() == r.Major;
    }

    private static async Task<IResult> RemotePostgresSeedAsync(RemotePostgresSeedRequest req, IDockerClient d, IConfiguration cfg, CancellationToken ct)
    {
        var s = req?.Source;
        if (s is null) return Results.Json(new { code = "remote_postgres.seed_invalid_request" }, statusCode: 400);
        var inspectResult = await RemotePostgresAsync(s, d, cfg, true, ct);
        if (inspectResult is not IValueHttpResult { Value: RemotePostgresAgentProof proof })
            return Results.Json(new { code = "remote_postgres.seed_source_unavailable" }, statusCode: 409);

        var seedSql = "CREATE TABLE IF NOT EXISTS dunckops_fixture (id INT PRIMARY KEY, payload TEXT NOT NULL, created_at TIMESTAMPTZ DEFAULT clock_timestamp()); " +
            "INSERT INTO dunckops_fixture (id, payload) SELECT i, md5('dunckops_lab_fixture_seed_' || i) FROM generate_series(1, 100) AS i ON CONFLICT (id) DO UPDATE SET payload = EXCLUDED.payload; " +
            "SELECT count(*)::text || ':' || md5(string_agg(id::text || ':' || payload, ',' ORDER BY id)) FROM dunckops_fixture;";
        var output = await RunRemotePostgresWriteSqlAsync(d, proof.ContainerId, s, seedSql, ct);
        var pieces = output?.Split(':');
        if (pieces is not { Length: 2 } || !int.TryParse(pieces[0], out var count) || count != 100 || !Regex.IsMatch(pieces[1], @"\A[0-9a-f]{32}\z"))
            return Results.Json(new { code = "remote_postgres.seed_failed" }, statusCode: 500);

        return Results.Ok(new { rowCount = count, checksumMd5 = pieces[1] });
    }

    private static async Task<IResult> RemotePostgresInspectFixtureAsync(RemotePostgresSeedRequest req, IDockerClient d, IConfiguration cfg, CancellationToken ct)
    {
        var s = req?.Source;
        if (s is null) return Results.Json(new { code = "remote_postgres.seed_invalid_request" }, statusCode: 400);
        var inspectResult = await RemotePostgresAsync(s, d, cfg, true, ct);
        if (inspectResult is not IValueHttpResult { Value: RemotePostgresAgentProof proof })
            return Results.Json(new { code = "remote_postgres.seed_source_unavailable" }, statusCode: 409);

        var checkSql = "SELECT count(*)::text || ':' || md5(string_agg(id::text || ':' || payload, ',' ORDER BY id)) FROM dunckops_fixture;";
        var output = await RunRemotePostgresSqlAsync(d, proof.ContainerId, s, checkSql, ct);
        var pieces = output?.Split(':');
        if (pieces is not { Length: 2 } || !int.TryParse(pieces[0], out var count) || !Regex.IsMatch(pieces[1], @"\A[0-9a-f]{32}\z"))
            return Results.Json(new { code = "remote_postgres.fixture_not_found" }, statusCode: 404);

        return Results.Ok(new { rowCount = count, checksumMd5 = pieces[1] });
    }

    internal static async Task<string?> RunRemotePostgresSqlAsync(IDockerClient d, string id, RemotePostgresRequest r, string sql, CancellationToken ct)
    {
        // Password travels over exec stdin, never command arguments, Docker environment metadata or logs.
        var exec = await d.Exec.ExecCreateContainerAsync(id, new()
        {
            AttachStdin = true, AttachStdout = true, AttachStderr = true,
            Cmd = ["/bin/sh", "-c", "IFS= read -r PGPASSWORD; export PGPASSWORD PGCONNECT_TIMEOUT=2 PGOPTIONS='-c default_transaction_read_only=on -c statement_timeout=3000'; exec psql -X -w -q -t -A -v ON_ERROR_STOP=1 -h 127.0.0.1 -U postgres -d \"$1\" -c \"$2\"", "verify", r.Name, sql]
        }, ct);
        using var transport = new DockerClientConfiguration(d.Configuration.EndpointBaseUri, credentials: new CopyAttachTransport(),
            defaultHttpRequestHeaders: new Dictionary<string, string> { ["Connection"] = "Upgrade", ["Upgrade"] = "tcp" });
        using var attached = transport.CreateClient();
        using var stream = await attached.Exec.StartAndAttachContainerExecAsync(exec.ID, false, ct);
        var input = Encoding.UTF8.GetBytes(r.Password + "\n");
        try { await stream.WriteAsync(input, 0, input.Length, ct); stream.CloseWrite(); }
        finally { CryptographicOperations.ZeroMemory(input); }
        var output = await stream.ReadOutputToEndAsync(ct);
        var result = await d.Exec.InspectContainerExecAsync(exec.ID, ct);
        return result.ExitCode == 0 ? output.stdout.Trim() : null;
    }

    internal static async Task<string?> RunRemotePostgresWriteSqlAsync(IDockerClient d, string id, RemotePostgresRequest r, string sql, CancellationToken ct)
    {
        var exec = await d.Exec.ExecCreateContainerAsync(id, new()
        {
            AttachStdin = true, AttachStdout = true, AttachStderr = true,
            // SQL may contain a new password. Send it through stdin too, never Docker exec arguments.
            Cmd = ["/bin/sh", "-c", "IFS= read -r PGPASSWORD; export PGPASSWORD PGCONNECT_TIMEOUT=5 PGOPTIONS='-c statement_timeout=10000'; exec psql -X -w -q -t -A -v ON_ERROR_STOP=1 -h 127.0.0.1 -U postgres -d \"$1\"", "write", r.Name]
        }, ct);
        using var transport = new DockerClientConfiguration(d.Configuration.EndpointBaseUri, credentials: new CopyAttachTransport(),
            defaultHttpRequestHeaders: new Dictionary<string, string> { ["Connection"] = "Upgrade", ["Upgrade"] = "tcp" });
        using var attached = transport.CreateClient();
        using var stream = await attached.Exec.StartAndAttachContainerExecAsync(exec.ID, false, ct);
        var input = Encoding.UTF8.GetBytes(r.Password + "\n" + sql + "\n");
        try { await stream.WriteAsync(input, 0, input.Length, ct); stream.CloseWrite(); }
        finally { CryptographicOperations.ZeroMemory(input); }
        var output = await stream.ReadOutputToEndAsync(ct);
        var result = await d.Exec.InspectContainerExecAsync(exec.ID, ct);
        return result.ExitCode == 0 ? output.stdout.Trim() : null;
    }
}
