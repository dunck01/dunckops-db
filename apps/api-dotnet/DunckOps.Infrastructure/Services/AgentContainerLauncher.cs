using System.Text;
using System.Text.RegularExpressions;
using DunckOps.Application.Interfaces;
using Microsoft.Extensions.Configuration;
using Renci.SshNet;

namespace DunckOps.Infrastructure.Services;

// Launches a pre-existing, digest-pinned agent container over authorized administrative SSH without pulling or replacing resources.
// Release identity comes from explicit operator configuration; unconfigured or invalid digests are rejected before SSH.
public sealed class AgentContainerLauncher(IConfiguration configuration) : IAgentContainerLauncher
{
    private static readonly SemaphoreSlim Gate = new(4, 4);
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);
    private string? ApprovedImage
    {
        get
        {
            return AgentReleaseApproval.Resolve(configuration)?.Image;
        }
    }

    public bool IsValidPrivateKey(string privateKey)
    {
        try
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(privateKey));
            using var key = new PrivateKeyFile(stream);
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return false;
        }
    }

    public bool IsApprovedReleaseConfigured
    {
        get
        {
            return AgentReleaseApproval.Resolve(configuration) != null;
        }
    }

    public async Task<AgentContainerLaunchOutcome> LaunchAsync(string host, int port, string? rootPrivateKey, string? rootPassword,
        string fingerprint, Guid bindingId, Guid agentId, Guid attemptId, CancellationToken cancellationToken,
        AgentAdministrativeExecution? execution = null, ApprovedAgentRelease? expectedRelease = null)
    {
        var hasKey = !string.IsNullOrWhiteSpace(rootPrivateKey);
        var hasPassword = !string.IsNullOrEmpty(rootPassword);
        var approval = AgentReleaseApproval.Resolve(configuration);
        var image = approval?.Image;
        var version = approval?.Version;
        if (!IsApprovedReleaseConfigured || expectedRelease != null &&
            (expectedRelease.Image != image || expectedRelease.Version != version || expectedRelease.ProtocolVersion != 1)) return AgentContainerLaunchOutcome.Rejected;
        if (string.IsNullOrWhiteSpace(host) || host.Length > 255 || host != host.Trim() || host.Any(char.IsControl) ||
            port is < 1 or > 65535 || rootPrivateKey?.Length > 32768 || rootPassword?.Length > 500 || hasKey == hasPassword || execution is { IsValid: false } ||
            fingerprint is null || !Regex.IsMatch(fingerprint, @"\ASHA256:[A-Za-z0-9+/]{43}\z", RegexOptions.CultureInvariant) ||
            bindingId == Guid.Empty || agentId == Guid.Empty || attemptId == Guid.Empty ||
            string.IsNullOrWhiteSpace(image) || string.IsNullOrWhiteSpace(version))
            return AgentContainerLaunchOutcome.Rejected;

        string script;
        try { script = AgentPreparationFenceProtocol.LaunchAgent(bindingId, agentId, attemptId, image, version); }
        catch (ArgumentException) { return AgentContainerLaunchOutcome.Rejected; }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(Deadline);
        var acquired = false;
        try
        {
            await Gate.WaitAsync(deadline.Token);
            acquired = true;
            using var keyStream = hasKey ? new MemoryStream(Encoding.UTF8.GetBytes(rootPrivateKey!)) : null;
            using var keyFile = keyStream is null ? null : new PrivateKeyFile(keyStream);
            var user = execution?.User ?? "root";
            AuthenticationMethod auth = keyFile is null
                ? new PasswordAuthenticationMethod(user, rootPassword!)
                : new PrivateKeyAuthenticationMethod(user, keyFile);
            var connection = new ConnectionInfo(await ServerSshDestinationPolicy.ResolveAsync(host, deadline.Token), port, user, auth) { Timeout = Deadline };
            using var ssh = new SshClient(connection);
            ssh.HostKeyReceived += (_, e) => e.CanTrust = string.Equals("SHA256:" + e.FingerPrintSHA256, fingerprint, StringComparison.Ordinal);
            await ssh.ConnectAsync(deadline.Token);
            using var command = ssh.CreateCommand(execution?.ShellCommand ?? "/bin/bash -s");
            command.CommandTimeout = Deadline;
            var commandExecution = command.ExecuteAsync(deadline.Token);
            var stdout = ReadBoundedAsync(command.OutputStream, deadline.Token);
            var stderr = ReadBoundedAsync(command.ExtendedOutputStream, deadline.Token);
            await using (var input = command.CreateInputStream())
                await input.WriteAsync(Encoding.UTF8.GetBytes(script), deadline.Token);
            await Task.WhenAll(commandExecution, stdout, stderr);
            if (command.ExitStatus != 0 || (await stderr).Length != 0) return AgentContainerLaunchOutcome.Unknown;
            return Encoding.ASCII.GetString(await stdout) switch
            {
                "launched_unverified" => AgentContainerLaunchOutcome.LaunchedUnverified,
                "image_unavailable" => AgentContainerLaunchOutcome.ImageUnavailable,
                "fenced" or "already_started" or "resource_conflict" or "busy" or "unavailable" => AgentContainerLaunchOutcome.Rejected,
                _ => AgentContainerLaunchOutcome.Unknown
            };
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return AgentContainerLaunchOutcome.Unknown;
        }
        finally
        {
            if (acquired) Gate.Release();
        }
    }

    private static async Task<byte[]> ReadBoundedAsync(Stream stream, CancellationToken cancellationToken)
    {
        var bytes = new byte[65];
        var length = 0;
        int count;
        while (length < bytes.Length && (count = await stream.ReadAsync(bytes.AsMemory(length), cancellationToken)) > 0)
            length += count;
        if (length > 64) throw new InvalidDataException("Agent launch response too large.");
        return bytes[..length];
    }
}
