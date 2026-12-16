using System.Text;
using System.Text.RegularExpressions;
using DunckOps.Application.Interfaces;
using Renci.SshNet;

namespace DunckOps.Infrastructure.Services;

public sealed class AgentAdministrativeAccessProbe : IAgentAdministrativeAccessProbe
{
    private static readonly SemaphoreSlim Gate = new(4, 4);
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(20);

    public async Task<AgentAdministrativeAccessStatus> CheckAsync(string host, int port, string user, string? privateKey,
        string fingerprint, CancellationToken cancellationToken, string? password = null)
    {
        var hasKey = !string.IsNullOrWhiteSpace(privateKey);
        var hasPassword = !string.IsNullOrEmpty(password);
        if (string.IsNullOrWhiteSpace(host) || host.Length > 255 || host != host.Trim() || host.Any(char.IsControl) ||
            port is < 1 or > 65535 || user is not ("root" or "db-pitr-agent") ||
            hasKey == hasPassword || privateKey?.Length > 32768 || password?.Length > 500 || (hasPassword && user != "root") ||
            fingerprint is null || !Regex.IsMatch(fingerprint, @"\ASHA256:[A-Za-z0-9+/]{43}\z", RegexOptions.CultureInvariant))
            return AgentAdministrativeAccessStatus.Unavailable;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(Deadline);
        var acquired = false;
        try
        {
            await Gate.WaitAsync(deadline.Token);
            acquired = true;
            using var stream = hasKey ? new MemoryStream(Encoding.UTF8.GetBytes(privateKey!)) : null;
            using var key = stream == null ? null : new PrivateKeyFile(stream);
            AuthenticationMethod authentication = key == null ? new PasswordAuthenticationMethod(user, password!) : new PrivateKeyAuthenticationMethod(user, key);
            using var ssh = new SshClient(new ConnectionInfo(await ServerSshDestinationPolicy.ResolveAsync(host, deadline.Token), port, user,
                authentication) { Timeout = Deadline });
            ssh.HostKeyReceived += (_, e) => e.CanTrust = string.Equals("SHA256:" + e.FingerPrintSHA256, fingerprint, StringComparison.Ordinal);
            await ssh.ConnectAsync(deadline.Token);
            var access = new AgentAdministrativeExecution(user, user != "root");
            // Same shell invocation as preparation; stdin contains only a read-only UID check.
            using var command = ssh.CreateCommand(access.ShellCommand);
            command.CommandTimeout = Deadline;
            var execution = command.ExecuteAsync(deadline.Token);
            var stdout = ReadBoundedAsync(command.OutputStream, deadline.Token);
            var stderr = ReadBoundedAsync(command.ExtendedOutputStream, deadline.Token);
            await using (var input = command.CreateInputStream())
                await input.WriteAsync(Encoding.ASCII.GetBytes("export PATH=/usr/sbin:/usr/bin:/sbin:/bin; [ \"$(id -u)\" = 0 ] && printf ready\n"), deadline.Token);
            await Task.WhenAll(execution, stdout, stderr);
            if (command.ExitStatus == 0 && Encoding.ASCII.GetString(await stdout) == "ready" && (await stderr).Length == 0)
                return AgentAdministrativeAccessStatus.Ready;
            return AgentAdministrativeAccessStatus.AdditionalAccessRequired;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return AgentAdministrativeAccessStatus.Unavailable;
        }
        finally
        {
            if (acquired) Gate.Release();
        }
    }

    private static async Task<byte[]> ReadBoundedAsync(Stream stream, CancellationToken ct)
    {
        var bytes = new byte[1025];
        var length = 0;
        int count;
        while (length < bytes.Length && (count = await stream.ReadAsync(bytes.AsMemory(length), ct)) > 0) length += count;
        if (length > 1024) throw new InvalidDataException("Administrative access response too large.");
        return bytes[..length];
    }
}
