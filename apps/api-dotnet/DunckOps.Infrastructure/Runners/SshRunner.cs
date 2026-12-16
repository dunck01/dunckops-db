using System.Text;
using DunckOps.Application.Interfaces;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace DunckOps.Infrastructure.Runners;

public class SshRunner : ISshRunner
{
    public async Task<RunnerResult> RunCommandAsync(string host, int port, string username, string? privateKey, string? password, string command, string? expectedFingerprint, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        var authMethod = GetAuthMethod(username, privateKey, password);
        var connectionInfo = new ConnectionInfo(host, port, username, authMethod);
        if (timeout.HasValue) connectionInfo.Timeout = timeout.Value;
        using var client = new SshClient(connectionInfo);

        var capturedFingerprint = "";
        client.HostKeyReceived += (sender, e) =>
        {
            capturedFingerprint = GetFingerprint(e, expectedFingerprint);
            e.CanTrust = string.IsNullOrEmpty(expectedFingerprint) || FingerprintsMatch(capturedFingerprint, expectedFingerprint);
        };

        await Task.Run(() => client.Connect(), cancellationToken);

        using var cmd = client.CreateCommand(command);
        if (timeout.HasValue) cmd.CommandTimeout = timeout.Value;
        var stdout = await Task.Run(() => cmd.Execute(), cancellationToken);
        var stderr = cmd.Error;

        client.Disconnect();

        return new RunnerResult(cmd.ExitStatus ?? -1, stdout.Trim(), stderr.Trim(), capturedFingerprint);
    }

    public async Task<RunnerResult> UploadAndExecuteScriptAsync(string host, int port, string username, string? privateKey, string? password, string scriptContent, string? expectedFingerprint, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        var commandDispatched = false;
        try
        {
            var authMethod = GetAuthMethod(username, privateKey, password);
            var connectionInfo = new ConnectionInfo(host, port, username, authMethod);
            if (timeout.HasValue) connectionInfo.Timeout = timeout.Value;

            using var sftpClient = new SftpClient(connectionInfo);
            if (timeout.HasValue) sftpClient.OperationTimeout = timeout.Value;
            var capturedFingerprint = "";
            sftpClient.HostKeyReceived += (sender, e) =>
            {
                capturedFingerprint = GetFingerprint(e, expectedFingerprint);
                e.CanTrust = string.IsNullOrEmpty(expectedFingerprint) || FingerprintsMatch(capturedFingerprint, expectedFingerprint);
            };

            var tempFileName = $"/tmp/dunckops-script-{Guid.NewGuid()}.sh";
            try
            {
                await Task.Run(() => sftpClient.Connect(), cancellationToken);
                using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(scriptContent)))
                {
                    await Task.Run(() => sftpClient.UploadFile(ms, tempFileName), cancellationToken);
                }

                using var sshClient = new SshClient(connectionInfo);
                // Bind execution to the same host that accepted the uploaded script,
                // even when no fingerprint was supplied for the initial connection.
                sshClient.HostKeyReceived += (sender, e) =>
                {
                    var fingerprint = GetFingerprint(e, capturedFingerprint);
                    e.CanTrust = FingerprintsMatch(fingerprint, capturedFingerprint);
                };
                await Task.Run(() => sshClient.Connect(), cancellationToken);

                var execCmd = $"chmod +x {tempFileName} && {tempFileName}; exit_code=$?; rm -f {tempFileName}; exit $exit_code";
                using var cmd = sshClient.CreateCommand(execCmd);
                if (timeout.HasValue) cmd.CommandTimeout = timeout.Value;
                // Once dispatch begins, communication failure must be treated as an unknown result.
                commandDispatched = true;
                var stdout = await Task.Run(() => cmd.Execute(), cancellationToken);
                var stderr = cmd.Error;

                sshClient.Disconnect();
                sftpClient.Disconnect();

                return new RunnerResult(cmd.ExitStatus ?? -1, stdout.Trim(), stderr.Trim(), capturedFingerprint);
            }
            finally
            {
                if (!commandDispatched && sftpClient.IsConnected)
                {
                    try
                    {
                        sftpClient.OperationTimeout = TimeSpan.FromSeconds(3);
                        sftpClient.DeleteFile(tempFileName);
                    }
                    catch { /* Only this operation's temporary script is eligible for cleanup. */ }
                }
            }
        }
        catch (Exception ex) when (!commandDispatched)
        {
            throw new SshBeforeExecutionException(ex);
        }
    }

    private static string GetFingerprint(HostKeyEventArgs key, string? expectedFingerprint)
        => expectedFingerprint?.StartsWith("SHA256:", StringComparison.Ordinal) == true
            ? "SHA256:" + key.FingerPrintSHA256
            : Convert.ToHexString(key.FingerPrint).ToLowerInvariant();

    private static bool FingerprintsMatch(string actual, string expected)
        => string.Equals(actual, expected, expected.StartsWith("SHA256:", StringComparison.Ordinal)
            ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    private static AuthenticationMethod GetAuthMethod(string username, string? privateKey, string? password)
    {
        if (!string.IsNullOrEmpty(privateKey))
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(privateKey));
            var pkFile = new PrivateKeyFile(stream);
            return new PrivateKeyAuthenticationMethod(username, pkFile);
        }

        return new PasswordAuthenticationMethod(username, password ?? "");
    }
}
