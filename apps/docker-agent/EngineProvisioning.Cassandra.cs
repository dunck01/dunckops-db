using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Cassandra;
using Docker.DotNet;
using Docker.DotNet.Models;
using ISession = Cassandra.ISession;

// Managed Apache Cassandra 5.0.x single-node profile (official image, unmodified):
// - PasswordAuthenticator + CassandraAuthorizer, verified after start through system_views.settings;
// - commitlog_segment_size 8MiB; closed segments are hard-linked into commitlog_archive by a capped script
//   (CASSANDRA_COMMITLOG_ARCHIVE_MAX_MB, default 4096): over the cap a GAP-<segment> marker is written
//   instead, so the archive never grows without limit and a collector fails the chain instead of
//   silently losing coverage. The collector moves segments out, keeping the archive bounded;
// - user_timestamps_enabled=false: client USING TIMESTAMP would make writetime-based PITR cuts unreliable;
// - first boot listens on loopback only; roles are bootstrapped through cqlsh inside the container
//   (secrets on stdin), then the node restarts with network access. The default cassandra superuser
//   loses login/superuser; the customer role is a non-superuser owning its keyspace.
internal static partial class EngineProvisioning
{
    internal const string CassandraDefaultImageVersion = "5.0.9";
    internal const string CassandraDataPath = "/var/lib/cassandra";
    internal const string CassandraArchivePath = "/var/lib/cassandra/commitlog_archive";
    private static readonly Regex CassandraIdentifier = new(@"\A[a-zA-Z][a-zA-Z0-9_]{0,47}\z", RegexOptions.CultureInvariant);

    internal static bool ValidCassandraIdentifiers(string? role, string? keyspace) =>
        role is not null && CassandraIdentifier.IsMatch(role) && role.ToLowerInvariant() is not ("cassandra" or "dunckops_bootstrap")
        && keyspace is not null && CassandraIdentifier.IsMatch(keyspace) && !keyspace.StartsWith("system", StringComparison.OrdinalIgnoreCase);

    internal static string CassandraImage(IConfiguration configuration, string version)
    {
        var configured = configuration["CASSANDRA_SERVER_IMAGE"]?.Trim();
        if (!string.IsNullOrEmpty(configured)) return configured;
        return $"cassandra:{(version == "5.0" ? CassandraDefaultImageVersion : version)}";
    }

    internal static (string MaxHeap, string NewHeap, long RequiredBytes) CassandraHeap(IConfiguration configuration)
    {
        var heapMb = int.TryParse(configuration["CASSANDRA_PROVISIONING_MAX_HEAP_MB"], out var parsed) && parsed is >= 512 and <= 8192 ? parsed : 1024;
        // Heap plus off-heap memtables, metaspace and page cache headroom.
        return ($"{heapMb}M", $"{Math.Max(128, heapMb / 5)}M", (heapMb + 768L) * 1024 * 1024);
    }

    internal static List<string> CassandraEnvironment(IConfiguration configuration, string operation)
    {
        var (maxHeap, newHeap, _) = CassandraHeap(configuration);
        return [$"MAX_HEAP_SIZE={maxHeap}", $"HEAP_NEWSIZE={newHeap}", $"CASSANDRA_CLUSTER_NAME=dunckops-{operation[..12]}", "TZ=UTC"];
    }

    internal const string CassandraBootstrapMarker = "/var/lib/cassandra/.dunckops-bootstrapped";

    internal const string CassandraArchiveMarker = "/var/lib/cassandra/commitlog_archive/.dunckops-archive-v1";

    internal static int CassandraArchiveCapMb(IConfiguration configuration) =>
        int.TryParse(configuration["CASSANDRA_COMMITLOG_ARCHIVE_MAX_MB"], out var cap) && cap is >= 256 and <= 1048576 ? cap : 4096;

    internal static string[] CassandraEntrypoint(IConfiguration configuration) =>
    [
        "/bin/bash", "-c",
        "set -eu; conf=/etc/cassandra; " +
        "sed -i -E 's/^authenticator: .*/authenticator: PasswordAuthenticator/; s/^authorizer: .*/authorizer: CassandraAuthorizer/; " +
        "s/^commitlog_segment_size: .*/commitlog_segment_size: 8MiB/; s/^user_timestamps_enabled: .*/user_timestamps_enabled: false/' \"$conf/cassandra.yaml\"; " +
        "grep -q '^user_timestamps_enabled:' \"$conf/cassandra.yaml\" || printf '\\nuser_timestamps_enabled: false\\n' >> \"$conf/cassandra.yaml\"; " +
        "grep -qx 'authenticator: PasswordAuthenticator' \"$conf/cassandra.yaml\"; grep -qx 'authorizer: CassandraAuthorizer' \"$conf/cassandra.yaml\"; " +
        $"chown cassandra:cassandra {CassandraDataPath}; " +
        // Archive script: the only writer of commitlog_archive besides the DunckOps collector.
        $"mkdir -p {CassandraArchivePath}; chown cassandra:cassandra {CassandraArchivePath}; chmod 0750 {CassandraArchivePath}; " +
        "printf '%s\\n' '#!/bin/sh' " +
        $"'d={CassandraArchivePath}' " +
        "'u=$(du -sk \"$d\" | cut -f1)' " +
        $"'if [ \"$u\" -ge {CassandraArchiveCapMb(configuration) * 1024L} ]; then : > \"$d/GAP-$2\"; exit 0; fi' " +
        "'ln \"$1\" \"$d/$2\" 2>/dev/null || : > \"$d/GAP-$2\"' 'exit 0' > \"$conf/dunckops-archive.sh\"; " +
        "printf 'archive_command=/bin/sh /etc/cassandra/dunckops-archive.sh %%path %%name\\n' > \"$conf/commitlog_archiving.properties\"; " +
        $"touch {CassandraArchiveMarker}; chown cassandra:cassandra {CassandraArchiveMarker}; " +
        // Until roles are bootstrapped, CQL is reachable only from inside the container.
        $"if [ ! -f {CassandraBootstrapMarker} ]; then export CASSANDRA_RPC_ADDRESS=127.0.0.1; fi; " +
        "exec /usr/local/bin/docker-entrypoint.sh cassandra -f"
    ];

    internal static async Task EnsureCassandraMemoryAsync(IConfiguration configuration, CancellationToken ct)
    {
        var (_, _, required) = CassandraHeap(configuration);
        var available = (await File.ReadAllLinesAsync("/proc/meminfo", ct))
            .Where(line => line.StartsWith("MemAvailable:", StringComparison.Ordinal))
            .Sum(line => long.Parse(Regex.Match(line, @"\d+").Value) * 1024);
        if (available < required) throw new ProvisioningFailure("cassandra_insufficient_memory");
    }

    internal const string CassandraCredentialsFile = "/run/engine-provisioning/cqlsh.credentials";

    // Bootstrap in three phases:
    // 1. Loopback only (rpc_address=127.0.0.1): idempotent steps via cqlsh inside the node. Admin credentials go
    //    through a 0600 file on tmpfs, never argv/env; the customer password travels in CQL on stdin. Every
    //    precondition is verified BEFORE the administrators are locked. Failures here may discard the target.
    // 2. Marker + restart: the node opens CQL to the network.
    // 3. Verification over the network. From here on the customer may already write data, so any failure
    //    preserves the target and requires reconciliation instead of automatic cleanup.
    // The customer role is NOT a superuser: Cassandra guardrails (user_timestamps_enabled=false) do not apply to
    // superusers, and client-supplied timestamps would break writetime-based PITR cuts.
    internal static async Task<string> BootstrapCassandraAsync(CreateEngineInstanceRequest request, string host, int port,
        IDockerClient docker, string containerId, CancellationToken ct)
    {
        using var ready = CancellationTokenSource.CreateLinkedTokenSource(ct);
        ready.CancelAfter(TimeSpan.FromMinutes(8));
        var role = Quote(request.Username!);
        var keyspace = Quote(request.DatabaseName!);
        const string bootstrapRole = "dunckops_bootstrap";
        var bootstrapPassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        try
        {
            // 1a. Default role over loopback (first boot only).
            while (!(await CqlshAsync(docker, containerId, "cassandra", "cassandra", "SELECT release_version FROM system.local;", ready.Token)).Ok)
            {
                await EnsureTargetRunningAsync(docker, containerId, ready.Token);
                await Task.Delay(TimeSpan.FromSeconds(3), ready.Token);
            }
            // 1b. Temporary superuser. ALTER makes a retried CREATE IF NOT EXISTS converge on the current secret.
            await StepAsync(docker, containerId, "cassandra", "cassandra",
                $"CREATE ROLE IF NOT EXISTS {bootstrapRole} WITH SUPERUSER = true AND LOGIN = true AND PASSWORD = {Literal(bootstrapPassword)};", ready.Token);
            await StepAsync(docker, containerId, "cassandra", "cassandra",
                $"ALTER ROLE {bootstrapRole} WITH SUPERUSER = true AND LOGIN = true AND PASSWORD = {Literal(bootstrapPassword)};", ready.Token);
            // 1c. Customer role, keyspace and grants: each statement idempotent and retried on its own.
            var password = Literal(request.Password!);
            foreach (var statement in new[]
            {
                $"CREATE ROLE IF NOT EXISTS {role} WITH SUPERUSER = false AND LOGIN = true AND PASSWORD = {password};",
                $"ALTER ROLE {role} WITH SUPERUSER = false AND LOGIN = true AND PASSWORD = {password};",
                $"CREATE KEYSPACE IF NOT EXISTS {keyspace} WITH replication = {{'class': 'NetworkTopologyStrategy', 'datacenter1': 1}};",
                $"GRANT ALL PERMISSIONS ON KEYSPACE {keyspace} TO {role};",
                // Settings, client sessions and disk usage for diagnostics and metrics. system_auth stays unreadable.
                $"GRANT SELECT ON KEYSPACE system_views TO {role};"
            })
                await StepAsync(docker, containerId, bootstrapRole, bootstrapPassword, statement, ready.Token);
            // 1d. Verify the profile while administrators are still usable.
            var checks = await StepAsync(docker, containerId, bootstrapRole, bootstrapPassword,
                "SELECT name, value FROM system_views.settings WHERE name IN ('authenticator', 'authorizer', 'user_timestamps_enabled');", ready.Token);
            if (!checks.Contains("PasswordAuthenticator", StringComparison.Ordinal) || !checks.Contains("CassandraAuthorizer", StringComparison.Ordinal))
                throw new ProvisioningFailure("cassandra_authentication_not_enforced");
            if (!System.Text.RegularExpressions.Regex.IsMatch(checks, @"user_timestamps_enabled\s*\|\s*false"))
                throw new ProvisioningFailure("cassandra_user_timestamps_guardrail_missing");
            var customer = await StepAsync(docker, containerId, bootstrapRole, bootstrapPassword,
                $"SELECT is_superuser, can_login FROM system_auth.roles WHERE role = {Literal(request.Username!)};", ready.Token);
            if (!System.Text.RegularExpressions.Regex.IsMatch(customer, @"False\s*\|\s*True")) throw new ProvisioningFailure("cassandra_requested_role_unverified");
            // 1e. Lock the default role, confirm, then lock the temporary superuser last.
            await StepAsync(docker, containerId, bootstrapRole, bootstrapPassword,
                $"ALTER ROLE cassandra WITH SUPERUSER = false AND LOGIN = false AND PASSWORD = {Literal(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)))};", ready.Token);
            var defaultRole = await StepAsync(docker, containerId, bootstrapRole, bootstrapPassword,
                "SELECT is_superuser, can_login FROM system_auth.roles WHERE role = 'cassandra';", ready.Token);
            if (!System.Text.RegularExpressions.Regex.IsMatch(defaultRole, @"False\s*\|\s*False")) throw new ProvisioningFailure("cassandra_default_role_not_disabled");
            await LockCassandraBootstrapAsync(docker, containerId, bootstrapRole, bootstrapPassword, ready.Token);
        }
        finally
        {
            try { await ExecAsync(docker, containerId, ["/bin/sh", "-c", $"rm -f {CassandraCredentialsFile}"], null, CancellationToken.None); } catch { /* Container gone or stopped. */ }
        }

        // 2. Open the network.
        if (!(await ExecAsync(docker, containerId, ["/bin/sh", "-c", $"touch {CassandraBootstrapMarker}"], null, ready.Token)).Ok)
            throw new ProvisioningFailure("cassandra_bootstrap_failed");
        try
        {
            await docker.Containers.RestartContainerAsync(containerId, new ContainerRestartParameters { WaitBeforeKillSeconds = 90 }, ready.Token);

            // 3a. The default role must not authenticate any more.
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    await using var _ = await CassandraSessionAsync(host, port, "cassandra", "cassandra", ready.Token);
                    throw new ProvisioningFailure("cassandra_default_role_not_disabled");
                }
                catch (Exception error) when (IsCassandraAuthFailure(error)) { break; }
                catch (Exception error) when (!ready.IsCancellationRequested && attempt < 60 && IsCassandraTransient(error))
                {
                    await EnsureTargetRunningAsync(docker, containerId, ready.Token);
                    await Task.Delay(TimeSpan.FromSeconds(3), ready.Token);
                }
            }

            // 3b. Verify as the customer role exactly what it will use.
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    await using var session = await CassandraSessionAsync(host, port, request.Username!, request.Password!, ready.Token);
                    var settings = (await session.ExecuteAsync(new SimpleStatement("SELECT name, value FROM system_views.settings"), ready.Token))
                        .ToDictionary(r => r.GetValue<string>("name"), r => r.GetValue<string>("value") ?? "", StringComparer.Ordinal);
                    if (!settings.GetValueOrDefault("authenticator", "").Contains("PasswordAuthenticator", StringComparison.Ordinal)
                        || !settings.GetValueOrDefault("authorizer", "").Contains("CassandraAuthorizer", StringComparison.Ordinal))
                        throw new ProvisioningFailure("cassandra_authentication_not_enforced");
                    if (settings.GetValueOrDefault("user_timestamps_enabled", "") != "false")
                        throw new ProvisioningFailure("cassandra_user_timestamps_guardrail_missing");
                    if ((await session.ExecuteAsync(new SimpleStatement(
                        "SELECT keyspace_name FROM system_schema.keyspaces WHERE keyspace_name = ?", request.DatabaseName!), ready.Token)).SingleOrDefault() is null)
                        throw new ProvisioningFailure("cassandra_keyspace_unverified");
                    var version = (await session.ExecuteAsync(new SimpleStatement("SELECT release_version FROM system.local"), ready.Token))
                        .Single().GetValue<string>("release_version");
                    if (!version.StartsWith("5.0.", StringComparison.Ordinal)) throw new ProvisioningFailure("cassandra_version_mismatch");
                    return version;
                }
                catch (Exception error) when (!ready.IsCancellationRequested && attempt < 20 && (IsCassandraTransient(error) || IsCassandraAuthFailure(error)))
                {
                    // Role propagation through the roles cache (roles_validity) can briefly reject a new login.
                    await Task.Delay(TimeSpan.FromSeconds(3), ready.Token);
                }
                catch (Exception error) when (IsCassandraAuthFailure(error))
                {
                    throw new ProvisioningFailure("cassandra_requested_role_unverified");
                }
            }
        }
        catch (Exception error) when (error is not ProvisioningFailure { PreserveTarget: true })
        {
            // CQL is already reachable with the customer credentials: data may exist. Never auto-delete.
            throw new ProvisioningFailure("cassandra_reconciliation_required") { PreserveTarget = true };
        }
    }

    // Runs cqlsh over loopback inside the node with CQL on stdin. Credentials are written to a 0600 file on
    // the container tmpfs and removed after the call. Output is returned to the caller and never logged.
    private static async Task<(bool Ok, string Output, bool AuthenticationRejected)> CqlshAsync(IDockerClient docker, string containerId, string user, string password, string cql, CancellationToken ct)
    {
        var credentials = $"[PlainTextAuthProvider]\nusername = {user}\npassword = {password}\n";
        if (!(await ExecAsync(docker, containerId, ["/bin/sh", "-c", $"umask 077; cat > {CassandraCredentialsFile}"], credentials, ct)).Ok)
            return (false, "", false);
        try { return await ExecAsync(docker, containerId, ["cqlsh", "--credentials", CassandraCredentialsFile, "--request-timeout=30", "127.0.0.1", "9042"], cql + "\n", ct); }
        finally { await ExecAsync(docker, containerId, ["/bin/sh", "-c", $"rm -f {CassandraCredentialsFile}"], null, CancellationToken.None); }
    }

    private static async Task LockCassandraBootstrapAsync(IDockerClient docker, string containerId, string user, string password, CancellationToken ct)
    {
        var statement = $"ALTER ROLE {user} WITH LOGIN = false AND PASSWORD = {Literal(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)))};";
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var locked = await CqlshAsync(docker, containerId, user, password, statement, ct);
            if (locked.Ok || locked.AuthenticationRejected) return;

            // A lost ALTER response is not proof of a lock. Only an explicit authentication
            // rejection confirms it; timeouts/connection/query errors keep CQL on loopback.
            var probe = await CqlshAsync(docker, containerId, user, password, "SELECT now() FROM system.local;", ct);
            if (probe.AuthenticationRejected) return;
            await EnsureTargetRunningAsync(docker, containerId, ct);
            await Task.Delay(TimeSpan.FromSeconds(3), ct);
        }
        throw new ProvisioningFailure("cassandra_bootstrap_failed");
    }

    // One idempotent bootstrap statement, retried until it succeeds; returns its output.
    private static async Task<string> StepAsync(IDockerClient docker, string containerId, string user, string password, string cql, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var result = await CqlshAsync(docker, containerId, user, password, cql, ct);
            if (result.Ok) return result.Output;
            await EnsureTargetRunningAsync(docker, containerId, ct);
            await Task.Delay(TimeSpan.FromSeconds(3), ct);
        }
        throw new ProvisioningFailure("cassandra_bootstrap_failed");
    }

    private static async Task<(bool Ok, string Output, bool AuthenticationRejected)> ExecAsync(IDockerClient docker, string containerId, IList<string> command, string? stdin, CancellationToken ct)
    {
        ContainerExecCreateResponse exec;
        try
        {
            exec = await docker.Exec.ExecCreateContainerAsync(containerId, new ContainerExecCreateParameters
            {
                AttachStdin = stdin is not null, AttachStdout = true, AttachStderr = true, Cmd = command
            }, ct);
        }
        catch (DockerApiException) when (!ct.IsCancellationRequested)
        {
            // Exec on a stopped node: report the real cause instead of a generic validation failure.
            await EnsureTargetRunningAsync(docker, containerId, ct);
            throw;
        }
        using var transport = new DockerClientConfiguration(docker.Configuration.EndpointBaseUri,
            credentials: new CopyAttachTransport(), defaultHttpRequestHeaders: new Dictionary<string, string>
            { ["Connection"] = "Upgrade", ["Upgrade"] = "tcp" });
        using var attached = transport.CreateClient();
        using var stream = await attached.Exec.StartAndAttachContainerExecAsync(exec.ID, false, ct);
        if (stdin is not null)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(stdin);
            try { await stream.WriteAsync(bytes, 0, bytes.Length, ct); stream.CloseWrite(); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        var (stdout, stderr) = await stream.ReadOutputToEndAsync(ct);
        // cqlsh 5.0.9 exits 2 on statement errors read from stdin; error text is a second safeguard.
        var exitCode = (await docker.Exec.InspectContainerExecAsync(exec.ID, ct)).ExitCode;
        var ok = exitCode == 0
            && !stderr.Contains("Error", StringComparison.Ordinal) && !stdout.Contains("Error from server", StringComparison.Ordinal);
        // cqlsh 5.0.9 reports initial connection failures on stderr and exits 1.
        // AuthenticationFailed also wraps auth-store unavailability. Recognize only the
        // explicit bad-password/disabled-login messages for the known temporary role.
        // Unknown diagnostics fail closed; never log or return stderr (it can contain secrets).
        var authenticationRejected = command[0] == "cqlsh" && exitCode == 1
            && Regex.IsMatch(stderr, @"^Connection error:[^\r\n]*\bAuthenticationFailed\([^\r\n]*message=""(?:Provided username dunckops_bootstrap and/or password are incorrect|dunckops_bootstrap is not permitted to log in)""", RegexOptions.Multiline | RegexOptions.CultureInvariant);
        return (ok, stdout, authenticationRejected);
    }

    // The driver reports authentication failures wrapped in NoHostAvailableException.
    private static bool IsCassandraAuthFailure(Exception error) => error is AuthenticationException
        || error is NoHostAvailableException noHost && noHost.Errors.Values.Any(IsCassandraAuthFailure)
        || error.InnerException is not null && IsCassandraAuthFailure(error.InnerException);

    private static bool IsCassandraTransient(Exception error) => !IsCassandraAuthFailure(error)
        && (error is NoHostAvailableException or OperationTimedOutException or UnavailableException or ReadTimeoutException
                or WriteTimeoutException or TimeoutException
            || error is DriverException && error.Message.Contains("consistency", StringComparison.OrdinalIgnoreCase));

    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";

    // Role options do not accept bind markers; passwords are validated free of control characters.
    private static string Literal(string value) => "'" + value.Replace("'", "''") + "'";

    internal sealed class CassandraSession(ICluster cluster, ISession session) : IAsyncDisposable
    {
        public async Task<RowSet> ExecuteAsync(IStatement statement, CancellationToken ct) => await session.ExecuteAsync(statement).WaitAsync(ct);

        public async ValueTask DisposeAsync()
        {
            try { await session.ShutdownAsync(); } catch { /* Best effort. */ }
            try { await cluster.ShutdownAsync(); } catch { /* Best effort. */ }
        }
    }

    internal static async Task<CassandraSession> CassandraSessionAsync(string host, int port, string username, string password, CancellationToken ct)
    {
        var cluster = Cluster.Builder().AddContactPoint(host).WithPort(port).WithCredentials(username, password)
            .WithSocketOptions(new SocketOptions().SetConnectTimeoutMillis(4000).SetReadTimeoutMillis(15000))
            .WithQueryOptions(new QueryOptions().SetConsistencyLevel(ConsistencyLevel.LocalOne))
            .WithReconnectionPolicy(new ConstantReconnectionPolicy(1000))
            .Build();
        try { return new CassandraSession(cluster, await cluster.ConnectAsync().WaitAsync(ct)); }
        catch { try { await cluster.ShutdownAsync(); } catch { } throw; }
    }
}
