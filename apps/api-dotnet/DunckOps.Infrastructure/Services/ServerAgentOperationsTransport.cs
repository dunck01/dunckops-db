using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DunckOps.Application.Interfaces;
using Microsoft.Extensions.Configuration;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace DunckOps.Infrastructure.Services;

public sealed partial class ServerAgentOperationsTransport(IConfiguration configuration, IAgentArtifactStore artifacts) : IServerAgentOperationsTransport
{
    public ApprovedAgentRelease? ApprovedRelease => AgentReleaseApproval.Resolve(configuration);

    public async Task<ServerConnectionProbe> DiagnoseAsync(ServerSshAccess access, CancellationToken ct)
    {
        var result = await RunAsync(access, "export PATH=/usr/sbin:/usr/bin:/sbin:/bin\n" +
            "if ! command -v docker >/dev/null 2>&1; then printf docker_missing; " +
            "elif env -i PATH=/usr/sbin:/usr/bin:/sbin:/bin HOME=/nonexistent DOCKER_HOST=unix:///var/run/docker.sock docker info >/dev/null 2>&1; then printf docker_ready; " +
            "else printf docker_unreachable; fi", null, false, TimeSpan.FromSeconds(25), ct);
        if (result is not ("docker_missing" or "docker_ready" or "docker_unreachable" or "dns_unavailable" or "destination_refused" or
            "host_key_mismatch" or "authentication_failed" or "connection_unavailable" or "access_invalid" or "result_unknown")) result = "result_unknown";
        return new(result, result switch {
            "dns_unavailable" or "destination_refused" => "address",
            "host_key_mismatch" => "host_key",
            "authentication_failed" => "authentication",
            "docker_ready" or "docker_missing" or "docker_unreachable" => "docker",
            _ => "ssh"
        });
    }

    public async Task<string> PrepareImageAsync(ServerSshAccess access, Guid bindingId, Guid agentId, Guid operationId,
        ApprovedAgentRelease release, bool observeOnly, CancellationToken ct)
    {
        if (release.Architecture != null)
        {
            if (release.Architecture is not ("amd64" or "arm64")) return "image_rejected";
            var machine = release.Architecture == "amd64" ? "x86_64" : "aarch64";
            var architecture = await RunAsync(access, $"if [ \"$(uname -m)\" = '{machine}' ]; then printf architecture_verified; else printf architecture_rejected; fi", null, false, TimeSpan.FromSeconds(25), ct);
            if (architecture != "architecture_verified") return architecture == "architecture_rejected" ? "image_rejected" : "image_unknown";
        }
        return release.ArchiveSha256 != null && !release.AllowRegistryDownload
            ? await ImportArchiveAsync(access, bindingId, agentId, operationId, release, observeOnly, ct)
            : await RunAsync(access, AgentPreparationFenceProtocol.PrepareImage(bindingId, agentId, operationId, release.Image, release.Version,
                !observeOnly && release.AllowRegistryDownload, observeOnly), null, true, TimeSpan.FromMinutes(5), ct);
    }

    public async Task<bool> VerifyRunningReleaseAsync(ServerSshAccess serviceAccess, Guid bindingId, ApprovedAgentRelease release, CancellationToken ct)
    {
        // Reuse strict immutable release validation before constructing a read-only Docker inspection.
        _ = AgentPreparationFenceProtocol.LaunchAgent(bindingId, Guid.NewGuid(), Guid.NewGuid(), release.Image, release.Version);
        var script = "export PATH=/usr/sbin:/usr/bin:/sbin:/bin\n" +
            "docker_local() { env -i PATH=/usr/sbin:/usr/bin:/sbin:/bin HOME=/nonexistent DOCKER_HOST=unix:///var/run/docker.sock docker \"$@\"; }\n" +
            $"image=$(docker_local image inspect --format '{{{{.Id}}}}' '{release.Image}' 2>/dev/null) || exit 1\n" +
            $"[ \"$(docker_local inspect --format '{{{{.Image}}}}|{{{{.State.Running}}}}' 'dunckops-remote-agent-{bindingId:N}' 2>/dev/null)\" = \"$image|true\" ] || exit 1\n" +
            $"[ \"$(docker_local image inspect --format '{{{{index .Config.Labels \"org.opencontainers.image.version\"}}}}' '{release.Image}' 2>/dev/null)\" = '{release.Version}' ] || exit 1\n" +
            "printf release_observed";
        return await RunAsync(serviceAccess, script, null, false, TimeSpan.FromSeconds(25), ct) == "release_observed";
    }

    public Task<string> ObservePreparationAsync(ServerSshAccess access, Guid bindingId, Guid agentId, Guid attemptId,
        string expectedAgentCredential, string? image, string? version, CancellationToken ct) => RunAsync(access,
            AgentPreparationFenceProtocol.ObservePreparation(bindingId, agentId, attemptId, image, version),
            expectedAgentCredential, true, TimeSpan.FromSeconds(30), ct);

    public Task<string> MaintainAsync(ServerSshAccess access, Guid bindingId, Guid agentId, Guid attemptId, Guid operationId,
        string action, string? input, ApprovedAgentRelease? release, bool observeOnly, CancellationToken ct, bool requireGate = false, Guid? previousUpdateId = null) => RunAsync(access,
            AgentPreparationFenceProtocol.Maintain(bindingId, agentId, attemptId, operationId, action, release?.Image, release?.Version, observeOnly, requireGate, previousUpdateId),
            input, true, TimeSpan.FromMinutes(2), ct);

    private static async Task<string> RunAsync(ServerSshAccess a, string script, string? secretInput, bool administrative,
        TimeSpan duration, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(a.Host) || a.Host.Length > 255 || a.Host.Any(char.IsControl) || a.Port is < 1 or > 65535 ||
            a.User is not ("root" or "db-pitr-agent") || a.UseSudo && a.User != "db-pitr-agent" ||
            administrative && a.User != "root" && !a.UseSudo ||
            string.IsNullOrWhiteSpace(a.PrivateKey) == string.IsNullOrEmpty(a.Password) || a.PrivateKey?.Length > 32768 || a.Password?.Length > 500 ||
            !Regex.IsMatch(a.Fingerprint ?? "", @"\ASHA256:[A-Za-z0-9+/]{43}\z")) return "access_invalid";
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(duration);
        IDisposable? concurrency = null;
        var hostMismatch = false;
        byte[]? inputBytes = null;
        try
        {
            concurrency = await ServerSshConcurrency.AcquireAsync(a.Host, deadline.Token);
            string address;
            try { address = await ServerSshDestinationPolicy.ResolveAsync(a.Host, deadline.Token); }
            catch (SocketException) { return "dns_unavailable"; }
            catch (System.Security.SecurityException) { return "destination_refused"; }
            using var keyStream = string.IsNullOrWhiteSpace(a.PrivateKey) ? null : new MemoryStream(Encoding.UTF8.GetBytes(a.PrivateKey));
            using var key = keyStream == null ? null : new PrivateKeyFile(keyStream);
            AuthenticationMethod auth = key == null ? new PasswordAuthenticationMethod(a.User, a.Password!) : new PrivateKeyAuthenticationMethod(a.User, key);
            // Resolve once and connect to this exact address; do not resolve again after policy evaluation.
            using var ssh = new SshClient(new ConnectionInfo(address, a.Port, a.User, auth) { Timeout = TimeSpan.FromSeconds(15) });
            ssh.HostKeyReceived += (_, e) => { hostMismatch = "SHA256:" + e.FingerPrintSHA256 != a.Fingerprint; e.CanTrust = !hostMismatch; };
            await ssh.ConnectAsync(deadline.Token);
            var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(script));
            var prefix = a.UseSudo ? "exec /usr/bin/sudo -n -u root -- /bin/bash" : "exec /bin/bash";
            using var command = ssh.CreateCommand($"{prefix} -c \"$(printf %s {encoded} | /usr/bin/base64 -d)\"");
            command.CommandTimeout = duration;
            var running = command.ExecuteAsync(deadline.Token);
            var output = ReadBounded(command.OutputStream, deadline.Token);
            var error = ReadBounded(command.ExtendedOutputStream, deadline.Token);
            await using (var input = command.CreateInputStream())
            {
                if (secretInput != null)
                {
                    inputBytes = Encoding.UTF8.GetBytes(secretInput + "\n");
                    await input.WriteAsync(inputBytes, deadline.Token);
                }
            }
            await Task.WhenAll(running, output, error);
            if (command.ExitStatus != 0 || (await error).Length != 0) return "result_unknown";
            var value = Encoding.ASCII.GetString(await output);
            return Regex.IsMatch(value, @"\A[a-z_]{1,64}\z") ? value : "result_unknown";
        }
        catch (SshAuthenticationException) { return "authentication_failed"; }
        catch (Exception) when (!ct.IsCancellationRequested) { return hostMismatch ? "host_key_mismatch" : "connection_unavailable"; }
        finally
        {
            if (inputBytes != null) CryptographicOperations.ZeroMemory(inputBytes);
            concurrency?.Dispose();
        }
    }
    private static async Task<byte[]> ReadBounded(Stream stream, CancellationToken ct)
    {
        var bytes = new byte[129]; var length = 0; int read;
        while (length < bytes.Length && (read = await stream.ReadAsync(bytes.AsMemory(length), ct)) > 0) length += read;
        if (length > 128) throw new InvalidDataException("Remote response exceeded its protocol limit.");
        return bytes[..length];
    }
}
