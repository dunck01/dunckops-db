using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DunckOps.Application.Interfaces;
using Renci.SshNet;

namespace DunckOps.Infrastructure.Services;

// Credentials travel only through the SSH authentication channel and command stdin.
// This stages a file; it does not install or start any container.
public sealed class AgentPreparationCredentialStager : IAgentPreparationCredentialStager
{
    private static readonly SemaphoreSlim Gate = new(4, 4);
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);

    public async Task<AgentCredentialStageOutcome> StageAsync(string host, int port, string? rootPrivateKey, string? rootPassword,
        string fingerprint, Guid bindingId, Guid agentId, Guid attemptId, string agentCredential, CancellationToken cancellationToken, AgentAdministrativeExecution? execution = null)
    {
        var hasKey = !string.IsNullOrWhiteSpace(rootPrivateKey);
        var hasPassword = !string.IsNullOrEmpty(rootPassword);
        if (string.IsNullOrWhiteSpace(host) || host.Length > 255 || host != host.Trim() || host.Any(char.IsControl) ||
            port is < 1 or > 65535 || rootPrivateKey?.Length > 32768 || rootPassword?.Length > 500 || hasKey == hasPassword || execution is { IsValid: false } ||
            fingerprint is null || !Regex.IsMatch(fingerprint, @"\ASHA256:[A-Za-z0-9+/]{43}\z", RegexOptions.CultureInvariant) ||
            bindingId == Guid.Empty || agentId == Guid.Empty || attemptId == Guid.Empty || !ValidCredential(agentCredential))
            return AgentCredentialStageOutcome.Rejected;

        var script = AgentPreparationFenceProtocol.StageCredential(bindingId, agentId, attemptId);
        var encodedScript = Convert.ToBase64String(Encoding.UTF8.GetBytes(script));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(Deadline);
        var acquired = false;
        byte[]? inputBytes = null;
        try
        {
            await Gate.WaitAsync(deadline.Token);
            acquired = true;
            using var keyStream = hasKey ? new MemoryStream(Encoding.UTF8.GetBytes(rootPrivateKey!)) : null;
            using var keyFile = keyStream is null ? null : new PrivateKeyFile(keyStream);
            var user = execution?.User ?? "root";
            AuthenticationMethod auth = keyFile is null ? new PasswordAuthenticationMethod(user, rootPassword!) :
                new PrivateKeyAuthenticationMethod(user, keyFile);
            var connection = new ConnectionInfo(await ServerSshDestinationPolicy.ResolveAsync(host, deadline.Token), port, user, auth) { Timeout = Deadline };
            using var ssh = new SshClient(connection);
            ssh.HostKeyReceived += (_, e) => e.CanTrust = string.Equals("SHA256:" + e.FingerPrintSHA256, fingerprint, StringComparison.Ordinal);
            await ssh.ConnectAsync(deadline.Token);
            // encodedScript is generated locally from fixed text and GUIDs; no secret is part of it.
            var prefix = execution?.UseSudo == true ? "exec /usr/bin/sudo -n -u root -- /bin/bash" : "exec /bin/bash";
            using var command = ssh.CreateCommand($"{prefix} -c \"$(printf %s {encodedScript} | /usr/bin/base64 -d)\"");
            command.CommandTimeout = Deadline;
            var commandExecution = command.ExecuteAsync(deadline.Token);
            var stdout = ReadBoundedAsync(command.OutputStream, deadline.Token);
            var stderr = ReadBoundedAsync(command.ExtendedOutputStream, deadline.Token);
            inputBytes = Encoding.ASCII.GetBytes(agentCredential + "\n");
            await using (var input = command.CreateInputStream()) await input.WriteAsync(inputBytes, deadline.Token);
            await Task.WhenAll(commandExecution, stdout, stderr);
            if (command.ExitStatus != 0 || (await stderr).Length != 0) return AgentCredentialStageOutcome.Unknown;
            return Encoding.ASCII.GetString(await stdout) switch
            {
                "staged" => AgentCredentialStageOutcome.Staged,
                "fenced" or "already_started" or "resource_conflict" or "busy" or "unavailable" or "invalid_input" => AgentCredentialStageOutcome.Rejected,
                _ => AgentCredentialStageOutcome.Unknown
            };
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return AgentCredentialStageOutcome.Unknown;
        }
        finally
        {
            if (inputBytes != null) CryptographicOperations.ZeroMemory(inputBytes);
            if (acquired) Gate.Release();
        }
    }

    private static bool ValidCredential(string value)
    {
        if (value is null || value.Length != 44) return false;
        Span<byte> decoded = stackalloc byte[32];
        try { return Convert.TryFromBase64String(value, decoded, out var written) && written == 32 && Convert.ToBase64String(decoded) == value; }
        finally { CryptographicOperations.ZeroMemory(decoded); }
    }

    private static async Task<byte[]> ReadBoundedAsync(Stream stream, CancellationToken cancellationToken)
    {
        var bytes = new byte[65];
        var length = 0;
        int count;
        while (length < bytes.Length && (count = await stream.ReadAsync(bytes.AsMemory(length), cancellationToken)) > 0) length += count;
        if (length > 64) throw new InvalidDataException("Credential staging response too large.");
        return bytes[..length];
    }
}
