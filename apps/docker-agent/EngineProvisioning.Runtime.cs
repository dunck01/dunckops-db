using Docker.DotNet;
using Docker.DotNet.Models;
using System.Net;
using System.Security.Cryptography;
using System.Text;

internal static partial class EngineProvisioning
{
    private const string BootstrapSecretPath = "/run/engine-provisioning/init.password";

    private static string CopyRuntimeImage(IConfiguration configuration, string engine, string family)
    {
        var version = configuration["ENGINE_COPY_RUNTIME_VERSION"]?.Trim();
        if (string.IsNullOrWhiteSpace(version))
            version = null;
        else if (!System.Text.RegularExpressions.Regex.IsMatch(version,
                      @"\A[0-9]+\.[0-9]+\.[0-9]+\z"))
            throw new ProvisioningFailure("invalid_copy_runtime_version");
        var prefix = configuration["ENGINE_COPY_RUNTIME_IMAGE_PREFIX"] ?? "dunckops-engine-copy-runtime";
        return $"{prefix}:{engine}-{family}" + (string.IsNullOrEmpty(version) ? "" : "-" + version);
    }

    private static bool AllowImagePull(IConfiguration configuration)
    {
        var pull = configuration["ENGINE_PROVISIONING_ALLOW_IMAGE_PULL"]?.Trim();
        if (string.IsNullOrEmpty(pull)) return true;
        return string.Equals(pull, "true", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<string> ResolveProvisioningNetworkAsync(IDockerClient docker,
        IConfiguration configuration, CancellationToken ct)
    {
        var network = configuration["ENGINE_PROVISIONING_NETWORK"];
        if (string.IsNullOrWhiteSpace(network)) network = configuration["BACKUP_RUNTIME_NETWORK"];
        if (string.IsNullOrWhiteSpace(network) && File.Exists("/.dockerenv"))
        {
            // Only the agent's own Docker metadata may supply the implicit network; never a caller container.
            var hostname = Dns.GetHostName();
            if (!System.Text.RegularExpressions.Regex.IsMatch(hostname, "^[a-f0-9]{12,64}$"))
                throw new ProvisioningFailure("operator_network_required");
            var self = await docker.Containers.InspectContainerAsync(hostname, ct);
            if (!self.ID.StartsWith(hostname, StringComparison.Ordinal) || self.NetworkSettings.Networks.Count != 1)
                throw new ProvisioningFailure("operator_network_required");
            network = self.NetworkSettings.Networks.Values.Single().NetworkID;
        }
        if (string.IsNullOrWhiteSpace(network)) network = "bridge";
        NetworkResponse inspected;
        try { inspected = await docker.Networks.InspectNetworkAsync(network, cancellationToken: ct); }
        catch (DockerApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            // A remote agent owns its engine network; local installs get theirs from Compose.
            if (!RemoteAgentDefaults.IsRemote(configuration) || network != RemoteAgentDefaults.EngineNetwork)
                throw new ProvisioningFailure("provisioning_network_missing");
            try
            {
                await docker.Networks.CreateNetworkAsync(new NetworksCreateParameters
                {
                    Name = network, Driver = "bridge", CheckDuplicate = true,
                    Labels = new Dictionary<string, string> { ["dunckops.managed"] = "true" }
                }, ct);
            }
            catch (DockerApiException create) when (create.StatusCode == HttpStatusCode.Conflict) { }
            inspected = await docker.Networks.InspectNetworkAsync(network, cancellationToken: ct);
        }
        if (inspected.Driver != "bridge" || string.IsNullOrWhiteSpace(inspected.ID))
            throw new ProvisioningFailure("provisioning_network_must_be_bridge");
        return inspected.ID;
    }

    private static string[] BootstrapEntrypoint(string engine, string operation = "")
    {
        var (marker, unset, command) = engine switch
        {
            "mysql" => ("/var/lib/mysql/mysql", "MYSQL_ROOT_PASSWORD_FILE", "set -- \"$0\" \"$@\"; exec /usr/local/bin/docker-entrypoint.sh mysqld \"$@\""),
            "mariadb" => ("/var/lib/mysql/mysql", "MARIADB_ROOT_PASSWORD_FILE", "set -- \"$0\" \"$@\"; exec /usr/local/bin/docker-entrypoint.sh mariadbd \"$@\""),
            "mongodb" => ("/data/db/WiredTiger", "MONGO_INITDB_ROOT_PASSWORD_FILE MONGO_INITDB_ROOT_USERNAME", "set -- \"$0\" \"$@\"; exec /usr/local/bin/docker-entrypoint.sh mongod --auth \"$@\""),
            _ => throw new ProvisioningFailure("unsupported_bootstrap_engine")
        };
        // The fixed script and _FILE paths are persisted, never password bytes. Existing initialized targets need no stdin on restart.
        var script = $"set -eu; if [ -e {marker} ]; then unset {unset}; {command}; fi; "
            + $"umask 077; IFS= read -r encoded; printf '%s' \"$encoded\" | base64 -d > {BootstrapSecretPath}; unset encoded; ";
        if (engine == "mongodb")
            script += $"if [ ! -f /data/db/keyfile ]; then openssl rand -base64 32 > /data/db/keyfile && chmod 400 /data/db/keyfile && chown mongodb:mongodb /data/db/keyfile; fi; chown mongodb:mongodb /run/engine-provisioning {BootstrapSecretPath}; ";
        return ["/bin/sh", "-c", script + command, .. RuntimeServerArguments(engine, operation)];
    }

    private static string[] RuntimeServerArguments(string engine, string operation)
    {
        if (engine == "mongodb") return ["--dbpath", "/data/db", "--replSet", "rs0", "--bind_ip_all", "--keyFile", "/data/db/keyfile"];
        if (engine is not ("mysql" or "mariadb")) return [];
        var serverId = BitConverter.ToUInt32(SHA256.HashData(Convert.FromHexString(operation)), 0) & 0x7fffffffU;
        if (serverId == 0) serverId = 1;
        var common = new[] { "--log-bin=binlog", $"--server-id={serverId}", "--binlog-format=ROW", "--binlog-row-image=FULL", "--skip-name-resolve" };
        return engine == "mariadb"
            ? [.. common, "--gtid-strict-mode=ON"]
            : [.. common, "--gtid-mode=OFF", "--enforce-gtid-consistency=ON"];
    }

    private static async Task EnsureTargetRunningAsync(IDockerClient docker, string id, CancellationToken ct)
    {
        if (!(await docker.Containers.InspectContainerAsync(id, ct)).State.Running)
            throw new ProvisioningFailure("target_exited_during_bootstrap");
    }


    private static async Task<bool> StartProtectedTargetAsync(IDockerClient docker, string id,
        string password, CancellationToken ct)
    {
        using var transport = new DockerClientConfiguration(docker.Configuration.EndpointBaseUri,
            credentials: new CopyAttachTransport(), defaultHttpRequestHeaders: new Dictionary<string, string>
            { ["Connection"] = "Upgrade", ["Upgrade"] = "tcp" });
        using var attach = transport.CreateClient();
        using var input = await attach.Containers.AttachContainerAsync(id, false,
            new ContainerAttachParameters { Stream = true, Stdin = true, Logs = "0" }, ct);
        if (!await docker.Containers.StartContainerAsync(id, new ContainerStartParameters(), ct)) return false;
        var raw = Encoding.UTF8.GetBytes(password);
        var encoded = new byte[((raw.Length + 2) / 3) * 4 + 1];
        try
        {
            System.Buffers.Text.Base64.EncodeToUtf8(raw, encoded, out _, out var written);
            encoded[written] = 10;
            await input.WriteAsync(encoded, 0, written + 1, ct);
            input.CloseWrite();
        }
        finally { CryptographicOperations.ZeroMemory(raw); CryptographicOperations.ZeroMemory(encoded); }
        return true;
    }

    private static async Task RemoveBootstrapSecretAsync(IDockerClient docker, string id,
        Guid companyId, string operation, CancellationToken ct)
    {
        var target = await docker.Containers.InspectContainerAsync(id, ct);
        if (!Owned(target.Config.Labels, companyId, operation)) throw new ProvisioningFailure("bootstrap_secret_ownership_mismatch");
        var created = await docker.Exec.ExecCreateContainerAsync(id, new ContainerExecCreateParameters
        { AttachStdout = true, AttachStderr = true, Cmd = ["/bin/sh", "-c", $"rm -f {BootstrapSecretPath}; test ! -e {BootstrapSecretPath}"] }, ct);
        using var stream = await docker.Exec.StartAndAttachContainerExecAsync(created.ID, false, ct);
        await stream.ReadOutputToEndAsync(ct);
        if ((await docker.Exec.InspectContainerExecAsync(created.ID, ct)).ExitCode != 0)
            throw new ProvisioningFailure("bootstrap_secret_cleanup_failed");
    }
}
