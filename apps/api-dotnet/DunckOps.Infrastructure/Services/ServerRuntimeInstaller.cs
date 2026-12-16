using System.Text;
using System.Text.RegularExpressions;
using DunckOps.Application.Interfaces;
using Renci.SshNet;

namespace DunckOps.Infrastructure.Services;

public sealed class ServerRuntimeInstaller : IServerRuntimeInstaller
{
    private static readonly SemaphoreSlim Gate = new(2, 2);
    private static readonly TimeSpan Deadline = TimeSpan.FromMinutes(8);
    // Distro package only, under the durable preparation lock/markers. No third-party install script.

    public async Task<ServerRuntimeInstallOutcome> InstallDockerRuntimeAsync(string host, int port, string rootPrivateKey,
        string fingerprint, CancellationToken cancellationToken, AgentAdministrativeExecution? execution = null,
        Guid? bindingId = null, Guid? agentId = null, Guid? attemptId = null)
    {
        if (string.IsNullOrWhiteSpace(host) || host.Length > 255 || host != host.Trim() || host.Any(char.IsControl) ||
            port is < 1 or > 65535 || string.IsNullOrWhiteSpace(rootPrivateKey) || rootPrivateKey.Length > 32768 || execution is { IsValid: false } ||
            fingerprint is null || !Regex.IsMatch(fingerprint, @"\ASHA256:[A-Za-z0-9+/]{43}\z", RegexOptions.CultureInvariant))
            return ServerRuntimeInstallOutcome.Unknown;

        // Legacy invocations cannot acquire the guarded protocol by inventing an identity.
        if (!bindingId.HasValue || !agentId.HasValue || !attemptId.HasValue) return ServerRuntimeInstallOutcome.Unsupported;
        var script = AgentPreparationFenceProtocol.InstallRuntime(bindingId.Value, agentId.Value, attemptId.Value);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(Deadline);
        var acquired = false;
        try
        {
            await Gate.WaitAsync(deadline.Token);
            acquired = true;
            using var keyStream = new MemoryStream(Encoding.UTF8.GetBytes(rootPrivateKey));
            using var keyFile = new PrivateKeyFile(keyStream);
            var user = execution?.User ?? "root";
            var connection = new ConnectionInfo(await ServerSshDestinationPolicy.ResolveAsync(host, deadline.Token), port, user, new PrivateKeyAuthenticationMethod(user, keyFile)) { Timeout = Deadline };
            using var ssh = new SshClient(connection);
            ssh.HostKeyReceived += (_, e) => e.CanTrust = string.Equals("SHA256:" + e.FingerPrintSHA256, fingerprint, StringComparison.Ordinal);
            await ssh.ConnectAsync(deadline.Token);
            using var command = ssh.CreateCommand(execution?.ShellCommand ?? "/bin/bash -s");
            command.CommandTimeout = Deadline;
            var commandExecution = command.ExecuteAsync(deadline.Token);
            var stdout = ReadBoundedAsync(command.OutputStream, deadline.Token);
            var stderr = ReadBoundedAsync(command.ExtendedOutputStream, deadline.Token);
            {
                await using var input = command.CreateInputStream();
                await input.WriteAsync(Encoding.UTF8.GetBytes(script), deadline.Token);
            }
            await Task.WhenAll(commandExecution, stdout, stderr);
            if (command.ExitStatus != 0) return ServerRuntimeInstallOutcome.Unknown;
            return Encoding.ASCII.GetString(await stdout) switch
            {
                "installed" => ServerRuntimeInstallOutcome.Installed,
                "unsupported" => ServerRuntimeInstallOutcome.Unsupported,
                _ => ServerRuntimeInstallOutcome.Unknown
            };
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return ServerRuntimeInstallOutcome.Unknown;
        }
        finally
        {
            if (acquired) Gate.Release();
        }
    }

    private static async Task<byte[]> ReadBoundedAsync(Stream stream, CancellationToken cancellationToken)
    {
        var bytes = new byte[33];
        var length = 0;
        int count;
        while (length < bytes.Length && (count = await stream.ReadAsync(bytes.AsMemory(length), cancellationToken)) > 0)
            length += count;
        if (length > 32) throw new InvalidDataException("Runtime install response too large.");
        return bytes[..length];
    }
}
