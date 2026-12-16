using System.Text;
using System.Text.RegularExpressions;
using DunckOps.Application.Interfaces;
using Renci.SshNet;

namespace DunckOps.Infrastructure.Services;

internal enum AgentPreparationFenceOutcome
{
    Unknown,
    Ready,
    FencedUnverified,
    Busy,
    OwnershipConflict,
    Unavailable,
    RecoveredUnstarted
}

// Infrastructure primitive only. Callers must persist intent before invoking it; it never retries.
// The SSH command and script contain only fixed text and validated identifiers, never credentials.
internal static class AgentPreparationFenceTransport
{
    private static readonly SemaphoreSlim Gate = new(4, 4);
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);

    public static Task<AgentPreparationFenceOutcome> ReconcileLedgerAsync(string host, int port, string? privateKey,
        string? password, string fingerprint, Guid bindingId, Guid agentId, Guid attemptId, DateTime completedAtUtc,
        DateTime observedAtUtc, bool observeOnly, CancellationToken ct, AgentAdministrativeExecution? execution = null) =>
        ExecuteAsync(host, port, privateKey, password, fingerprint, bindingId, agentId, attemptId, ct,
            execution: execution, ledgerReviewScript: AgentPreparationFenceProtocol.ReconcileLedger(bindingId, agentId, attemptId,
                completedAtUtc, observedAtUtc, observeOnly));

    public static Task<AgentPreparationFenceOutcome> InitializeAsync(string host, int port, string? privateKey,
        string? password, string fingerprint, Guid bindingId, Guid agentId, CancellationToken cancellationToken, AgentAdministrativeExecution? execution = null) =>
        ExecuteAsync(host, port, privateKey, password, fingerprint, bindingId, agentId, null, cancellationToken, execution: execution);

    public static Task<AgentPreparationFenceOutcome> FenceAsync(string host, int port, string? privateKey,
        string? password, string fingerprint, Guid bindingId, Guid agentId, Guid attemptId, CancellationToken cancellationToken) =>
        ExecuteAsync(host, port, privateKey, password, fingerprint, bindingId, agentId, attemptId, cancellationToken);

    public static Task<AgentPreparationFenceOutcome> RecoverAsync(string host, int port, string? privateKey,
        string? password, string fingerprint, Guid bindingId, Guid agentId, Guid attemptId, Guid nextExecutionId,
        CancellationToken cancellationToken, AgentAdministrativeExecution? execution = null) =>
        ExecuteAsync(host, port, privateKey, password, fingerprint, bindingId, agentId, attemptId, cancellationToken, nextExecutionId, execution);

    private static async Task<AgentPreparationFenceOutcome> ExecuteAsync(string host, int port, string? privateKey,
        string? password, string fingerprint, Guid bindingId, Guid agentId, Guid? attemptId, CancellationToken cancellationToken,
        Guid? nextExecutionId = null, AgentAdministrativeExecution? execution = null, string? ledgerReviewScript = null)
    {
        var hasPrivateKey = !string.IsNullOrWhiteSpace(privateKey);
        var hasPassword = !string.IsNullOrEmpty(password);
        if (string.IsNullOrWhiteSpace(host) || host.Length > 255 || host != host.Trim() || host.Any(char.IsControl) ||
            port is < 1 or > 65535 || privateKey?.Length > 32768 || password?.Length > 500 ||
            hasPrivateKey == hasPassword || execution is { IsValid: false } ||
            fingerprint is null || !Regex.IsMatch(fingerprint, @"\ASHA256:[A-Za-z0-9+/]{43}\z", RegexOptions.CultureInvariant) ||
            bindingId == Guid.Empty || agentId == Guid.Empty || attemptId == Guid.Empty)
            return AgentPreparationFenceOutcome.Unavailable;

        var script = ledgerReviewScript ?? (nextExecutionId.HasValue && attemptId.HasValue
            ? AgentPreparationFenceProtocol.Recover(bindingId, agentId, attemptId.Value, nextExecutionId.Value)
            : attemptId.HasValue
            ? AgentPreparationFenceProtocol.Fence(bindingId, agentId, attemptId.Value)
            : AgentPreparationFenceProtocol.Initialize(bindingId, agentId));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(Deadline);
        var acquired = false;
        try
        {
            await Gate.WaitAsync(deadline.Token);
            acquired = true;
            using var keyStream = hasPrivateKey ? new MemoryStream(Encoding.UTF8.GetBytes(privateKey!)) : null;
            using var keyFile = keyStream is null ? null : new PrivateKeyFile(keyStream);
            var user = execution?.User ?? "root";
            AuthenticationMethod auth = keyFile is null
                ? new PasswordAuthenticationMethod(user, password!)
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
            {
                var data = Encoding.UTF8.GetBytes(script);
                await input.WriteAsync(data, deadline.Token);
            }
            await Task.WhenAll(commandExecution, stdout, stderr);
            if (command.ExitStatus != 0 || (await stderr).Length != 0) return AgentPreparationFenceOutcome.Unknown;
            var outcome = Encoding.ASCII.GetString(await stdout);
            return (attemptId.HasValue, outcome) switch
            {
                (false, "ready") => AgentPreparationFenceOutcome.Ready,
                (true, "ready") when ledgerReviewScript != null => AgentPreparationFenceOutcome.Ready,
                (true, "fenced_unverified") => AgentPreparationFenceOutcome.FencedUnverified,
                (true, "recovered_unstarted") when nextExecutionId.HasValue => AgentPreparationFenceOutcome.RecoveredUnstarted,
                (_, "busy") => AgentPreparationFenceOutcome.Busy,
                (false, "ownership_conflict") => AgentPreparationFenceOutcome.OwnershipConflict,
                (_, "unavailable") => AgentPreparationFenceOutcome.Unavailable,
                _ => AgentPreparationFenceOutcome.Unknown
            };
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // A timeout or disconnect cannot establish whether the remote command ran.
            return AgentPreparationFenceOutcome.Unknown;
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
        if (length > 64) throw new InvalidDataException("Fence response too large.");
        return bytes[..length];
    }
}
