using System.Text;
using DunckOps.Application.Interfaces;
using Renci.SshNet;

namespace DunckOps.Infrastructure.Services;

public sealed partial class ServerAgentOperationsTransport
{
    private async Task<string> ImportArchiveAsync(ServerSshAccess access, Guid binding, Guid agent, Guid operation,
        ApprovedAgentRelease release, bool observeOnly, CancellationToken ct)
    {
        var script = AgentPreparationFenceProtocol.ImportArchive(binding, agent, operation, release, observeOnly);
        if (observeOnly) return await RunAsync(access, script, null, true, TimeSpan.FromSeconds(30), ct);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromMinutes(8));
        Stream archive;
        try { archive = await artifacts.OpenApprovedAsync(release, deadline.Token); }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return await RunAsync(access, AgentPreparationFenceProtocol.ImportArchive(binding, agent, operation, release, false, canUpload: false),
                null, true, TimeSpan.FromSeconds(30), ct);
        }
        await using var ownedArchive = archive;
        try
        {
            using var lease = await ServerSshConcurrency.AcquireAsync(access.Host, deadline.Token);
            using var keyStream = access.PrivateKey == null ? null : new MemoryStream(Encoding.UTF8.GetBytes(access.PrivateKey));
            using var key = keyStream == null ? null : new PrivateKeyFile(keyStream);
            AuthenticationMethod method = key == null ? new PasswordAuthenticationMethod(access.User, access.Password!) : new PrivateKeyAuthenticationMethod(access.User, key);
            using var ssh = new SshClient(new ConnectionInfo(await ServerSshDestinationPolicy.ResolveAsync(access.Host, deadline.Token), access.Port, access.User, method)
                { Timeout = TimeSpan.FromSeconds(15) });
            ssh.HostKeyReceived += (_, e) => e.CanTrust = "SHA256:" + e.FingerPrintSHA256 == access.Fingerprint;
            await ssh.ConnectAsync(deadline.Token);
            var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(script));
            var prefix = access.UseSudo ? "exec /usr/bin/sudo -n -u root -- /bin/bash" : "exec /bin/bash";
            using var command = ssh.CreateCommand($"{prefix} -c \"$(printf %s {encoded} | /usr/bin/base64 -d)\"");
            command.CommandTimeout = TimeSpan.FromMinutes(8);
            var execution = command.ExecuteAsync(deadline.Token);
            var output = ReadBounded(command.OutputStream, deadline.Token); var error = ReadBounded(command.ExtendedOutputStream, deadline.Token);
            await using (var input = command.CreateInputStream())
            {
                try { await archive.CopyToAsync(input, 65536, deadline.Token); }
                catch (IOException) { /* A preexisting-image terminal receipt may have closed stdin without consuming bytes. */ }
            }
            await Task.WhenAll(execution, output, error);
            if (command.ExitStatus != 0 || (await error).Length != 0) return "image_unknown";
            var value = Encoding.ASCII.GetString(await output);
            return value is "image_ready" or "image_rejected" or "image_unavailable" ? value : "image_unknown";
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return "image_unknown"; }
    }
}
