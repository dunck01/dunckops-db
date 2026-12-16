using System.Text;
using System.Text.RegularExpressions;
using DunckOps.Application.Interfaces;
using Renci.SshNet;

namespace DunckOps.Infrastructure.Services;

public sealed class ServerAgentPreparationPreflight : IServerAgentPreparationPreflight
{
    private static readonly SemaphoreSlim Gate = new(8, 8);
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(20);
    private const string Command = "export PATH=/usr/sbin:/usr/bin:/sbin:/bin; " +
        "if ! command -v docker >/dev/null 2>&1; then printf docker_missing; " +
        "elif env -i PATH=/usr/sbin:/usr/bin:/sbin:/bin HOME=/nonexistent DOCKER_HOST=unix:///var/run/docker.sock docker info >/dev/null 2>&1; " +
        "then printf docker_ready; else printf docker_unreachable; fi";

    public async Task<AgentDockerPreflightStatus> InspectAsync(string host, int port, string user, string privateKey,
        string fingerprint, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(host) || host.Length > 255 || host != host.Trim() || host.Any(char.IsControl) ||
            port is < 1 or > 65535 || string.IsNullOrWhiteSpace(user) || user.Length > 128 || user.Any(char.IsControl) ||
            string.IsNullOrWhiteSpace(privateKey) || privateKey.Length > 32768 ||
            fingerprint is null || !Regex.IsMatch(fingerprint, @"\ASHA256:[A-Za-z0-9+/]{43}\z", RegexOptions.CultureInvariant))
            return AgentDockerPreflightStatus.Unavailable;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(Deadline);
        var acquired = false;
        try
        {
            await Gate.WaitAsync(deadline.Token);
            acquired = true;
            using var keyStream = new MemoryStream(Encoding.UTF8.GetBytes(privateKey));
            using var keyFile = new PrivateKeyFile(keyStream);
            var connection = new ConnectionInfo(await ServerSshDestinationPolicy.ResolveAsync(host, deadline.Token), port, user, new PrivateKeyAuthenticationMethod(user, keyFile)) { Timeout = Deadline };
            using var ssh = new SshClient(connection);
            ssh.HostKeyReceived += (_, e) => e.CanTrust = string.Equals("SHA256:" + e.FingerPrintSHA256, fingerprint, StringComparison.Ordinal);
            await ssh.ConnectAsync(deadline.Token);
            using var command = ssh.CreateCommand(Command);
            command.CommandTimeout = Deadline;
            var execution = command.ExecuteAsync(deadline.Token);
            var stdout = ReadBoundedAsync(command.OutputStream, deadline.Token);
            var stderr = ReadBoundedAsync(command.ExtendedOutputStream, deadline.Token);
            await Task.WhenAll(execution, stdout, stderr);
            if (command.ExitStatus != 0 || (await stderr).Length != 0) return AgentDockerPreflightStatus.Unavailable;
            return Encoding.ASCII.GetString(await stdout) switch
            {
                "docker_missing" => AgentDockerPreflightStatus.DockerMissing,
                "docker_unreachable" => AgentDockerPreflightStatus.DockerUnreachable,
                "docker_ready" => AgentDockerPreflightStatus.DockerReady,
                _ => AgentDockerPreflightStatus.Unavailable
            };
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return AgentDockerPreflightStatus.Unavailable;
        }
        finally
        {
            if (acquired) Gate.Release();
        }
    }

    private static async Task<byte[]> ReadBoundedAsync(Stream stream, CancellationToken cancellationToken)
    {
        var bytes = new byte[257];
        var length = 0;
        int count;
        while (length < bytes.Length && (count = await stream.ReadAsync(bytes.AsMemory(length), cancellationToken)) > 0)
            length += count;
        if (length > 256) throw new InvalidDataException("Preflight response too large.");
        return bytes[..length];
    }
}
