using System.Net.Http.Json;
using System.Text;
using System.Text.RegularExpressions;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Renci.SshNet;

namespace DunckOps.Infrastructure.Services;

public sealed class ServerAgentTunnelClient(
    IApplicationDbContext context,
    IServerBootstrapDbContext bootstrap,
    IServerAgentDbContext agents,
    IEncryptionService encryption) : IServerAgentTunnelClient
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(20);
    private const uint RemoteAgentPort = 8080;

    private sealed record Snapshot(
        Guid CompanyId,
        Guid ServerId,
        string Host,
        int SshPort,
        Guid BootstrapOperationId,
        Guid ServiceKeySecretId,
        string ExpectedFingerprint,
        Guid BindingId,
        Guid AgentInstanceId,
        Guid CredentialId,
        long BindingRevision,
        long TransportRevision,
        Guid AttemptId,
        long AttemptRevision);

    public async Task<T> ExecuteAsync<T>(
        ServerAgentExecutionTarget target,
        TimeSpan timeout,
        Func<HttpClient, CancellationToken, Task<T>> action,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(action);
        if (target.CompanyId == Guid.Empty || target.ServerId == Guid.Empty ||
            target.BindingId == Guid.Empty || target.AgentInstanceId == Guid.Empty ||
            (target.ExpectedBindingRevision.HasValue && target.ExpectedBindingRevision.Value < 1) ||
            timeout <= TimeSpan.Zero)
            throw new ForbiddenException(
                LocalizedText.Select("Destino de agente remoto inválido.", "Invalid remote agent target."),
                "server_agent.target_invalid");

        var snapshot = await LoadValidSnapshotAsync(target, cancellationToken)
            ?? throw new ForbiddenException(
                LocalizedText.Select("Vínculo do agente remoto inativo, ausente ou divergente.", "Remote agent binding is inactive, missing, or divergent."),
                "server_agent.binding_not_active");

        var secret = await context.Secrets.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == snapshot.ServiceKeySecretId && x.CompanyId == target.CompanyId && x.IsActive, cancellationToken);
        var credential = await agents.ServerAgentCredentials.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == snapshot.CredentialId && x.CompanyId == target.CompanyId && x.IsActive, cancellationToken);
        if (secret is null || string.IsNullOrWhiteSpace(secret.EncryptedValue) ||
            credential is null || string.IsNullOrWhiteSpace(credential.EncryptedValue))
            throw new ForbiddenException(
                LocalizedText.Select("Credenciais do agente remoto indisponíveis.", "Remote agent credentials are unavailable."),
                "server_agent.credentials_unavailable");

        string privateKey;
        string agentKey;
        try
        {
            privateKey = encryption.Decrypt(secret.EncryptedValue);
            agentKey = encryption.Decrypt(credential.EncryptedValue);
        }
        catch
        {
            throw new ForbiddenException(
                LocalizedText.Select("Credenciais do agente remoto inválidas.", "Remote agent credentials are invalid."),
                "server_agent.credentials_invalid");
        }

        if (string.IsNullOrWhiteSpace(privateKey) || privateKey.Length > 32768 ||
            string.IsNullOrWhiteSpace(agentKey) || !Regex.IsMatch(agentKey, @"\A[A-Za-z0-9+/]{43}=\z", RegexOptions.CultureInvariant))
            throw new ForbiddenException(
                LocalizedText.Select("Credenciais do agente remoto inválidas.", "Remote agent credentials are invalid."),
                "server_agent.credentials_invalid");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        IDisposable? concurrency = null;
        T result;
        try
        {
            concurrency = await ServerSshConcurrency.AcquireAsync(snapshot.Host, deadline.Token);

            using var keyStream = new MemoryStream(Encoding.UTF8.GetBytes(privateKey));
            using var keyFile = new PrivateKeyFile(keyStream);
            var connection = new ConnectionInfo(await ServerSshDestinationPolicy.ResolveAsync(snapshot.Host, deadline.Token), snapshot.SshPort, "db-pitr-agent",
                new PrivateKeyAuthenticationMethod("db-pitr-agent", keyFile))
            {
                Timeout = ConnectTimeout
            };
            using var ssh = new SshClient(connection);
            ssh.HostKeyReceived += (_, e) => e.CanTrust = string.Equals("SHA256:" + e.FingerPrintSHA256, snapshot.ExpectedFingerprint, StringComparison.Ordinal);
            await ssh.ConnectAsync(deadline.Token);

            using var tunnel = new ForwardedPortLocal("127.0.0.1", 0, "127.0.0.1", RemoteAgentPort);
            ssh.AddForwardedPort(tunnel);
            tunnel.Start();

            using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false };
            using var http = new HttpClient(handler)
            {
                BaseAddress = new Uri($"http://127.0.0.1:{tunnel.BoundPort}/"),
                Timeout = Timeout.InfiniteTimeSpan
            };
            http.DefaultRequestHeaders.Add("X-Agent-Key", agentKey);
            http.DefaultRequestHeaders.Add("X-DunckOps-Binding-Revision", snapshot.BindingRevision.ToString(System.Globalization.CultureInfo.InvariantCulture));

            var challenge = AgentIdentityChallengeVerifier.Create(
                snapshot.CompanyId, snapshot.ServerId, snapshot.BindingId, snapshot.AttemptId);
            using (var challengeDeadline = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token))
            {
                challengeDeadline.CancelAfter(ConnectTimeout);
                using var challengeRequest = new HttpRequestMessage(HttpMethod.Post, "api/agent-identity/challenge")
                {
                    Content = JsonContent.Create(challenge)
                };
                using var challengeResponse = await http.SendAsync(
                    challengeRequest, HttpCompletionOption.ResponseHeadersRead, challengeDeadline.Token);
                if (!challengeResponse.IsSuccessStatusCode || challengeResponse.Content.Headers.ContentLength > 4096)
                    throw new ForbiddenException(
                        LocalizedText.Select("Identidade do agente remoto não pôde ser verificada pelo túnel SSH.", "Remote agent identity could not be verified over the SSH tunnel."),
                        "server_agent.identity_unverified");

                await using var challengeStream = await challengeResponse.Content.ReadAsStreamAsync(challengeDeadline.Token);
                var bytes = new byte[4097];
                var length = 0;
                int read;
                while (length < bytes.Length && (read = await challengeStream.ReadAsync(bytes.AsMemory(length), challengeDeadline.Token)) > 0)
                    length += read;

                if (length > 4096 || !AgentIdentityChallengeVerifier.Matches(bytes.AsMemory(0, length), challenge, snapshot.AgentInstanceId))
                    throw new ForbiddenException(
                        LocalizedText.Select("Identidade do agente remoto divergiu do vínculo ativo.", "Remote agent identity diverged from the active binding."),
                        "server_agent.identity_mismatch");
            }

            result = await action(http, deadline.Token);
        }
        catch (ForbiddenException)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is Renci.SshNet.Common.SshException or System.Net.Sockets.SocketException)
        {
            throw new HttpRequestException("Remote agent SSH tunnel unavailable.");
        }
        finally
        {
            concurrency?.Dispose();
        }

        var current = await LoadValidSnapshotAsync(target, cancellationToken);
        if (current != snapshot)
            throw new ForbiddenException(
                LocalizedText.Select("Vínculo do servidor mudou durante a operação.", "Server agent binding changed during the operation."),
                "server_agent.snapshot_changed");

        return result;
    }

    private async Task<Snapshot?> LoadValidSnapshotAsync(ServerAgentExecutionTarget target, CancellationToken ct)
    {
        var server = await context.Servers.AsNoTracking()
            .SingleOrDefaultAsync(x => x.CompanyId == target.CompanyId && x.Id == target.ServerId && x.IsActive, ct);
        if (server is null || string.IsNullOrWhiteSpace(server.Host) || server.Host.Length > 255 ||
            server.Host != server.Host.Trim() || server.Host.Any(char.IsControl) || server.SshPort is < 1 or > 65535)
            return null;

        var completedOps = await bootstrap.ServerBootstrapOperations.AsNoTracking()
            .Where(x => x.CompanyId == target.CompanyId && x.ServerId == target.ServerId && x.State == ServerBootstrapState.Completed)
            .OrderByDescending(x => x.UpdatedAt ?? x.CreatedAt)
            .Take(2)
            .ToListAsync(ct);
        if (completedOps.Count != 1) return null;
        var op = completedOps[0];
        if (op.ServiceKeySecretId == Guid.Empty ||
            !Regex.IsMatch(op.ExpectedFingerprint ?? "", @"\ASHA256:[A-Za-z0-9+/]{43}\z", RegexOptions.CultureInvariant))
            return null;

        var binding = await agents.ServerAgentBindings.AsNoTracking()
            .SingleOrDefaultAsync(x => x.CompanyId == target.CompanyId && x.ServerId == target.ServerId &&
                x.Id == target.BindingId && x.IsActive && x.State == "active", ct);
        if (binding is null || binding.AgentInstanceId != target.AgentInstanceId ||
            binding.CredentialId == Guid.Empty || binding.Revision < 1 ||
            (target.ExpectedBindingRevision.HasValue && binding.Revision != target.ExpectedBindingRevision.Value))
            return null;

        var transportHost = binding.VerifiedTransportHost ?? op.Host;
        var transportPort = binding.VerifiedTransportPort ?? op.SshPort;
        if ((binding.VerifiedTransportHost is null) != (binding.VerifiedTransportPort is null) ||
            !string.Equals(transportHost, server.Host, StringComparison.Ordinal) || transportPort != server.SshPort)
            return null;

        var attempt = await agents.ServerAgentPreparationAttempts.AsNoTracking()
            .SingleOrDefaultAsync(x => x.CompanyId == target.CompanyId && x.ServerId == target.ServerId &&
                x.BindingId == binding.Id && x.IsActive && x.State == "verified", ct);
        if (attempt is null ||
            !string.Equals(attempt.Host, op.Host, StringComparison.Ordinal) ||
            attempt.SshPort != op.SshPort ||
            !string.Equals(attempt.SshUser, "db-pitr-agent", StringComparison.Ordinal) ||
            attempt.SshKeySecretId != op.ServiceKeySecretId ||
            !string.Equals(attempt.ExpectedFingerprint, op.ExpectedFingerprint, StringComparison.Ordinal))
            return null;

        return new Snapshot(
            target.CompanyId,
            target.ServerId,
            server.Host,
            server.SshPort,
            op.Id,
            op.ServiceKeySecretId,
            op.ExpectedFingerprint!,
            binding.Id,
            binding.AgentInstanceId,
            binding.CredentialId,
            binding.Revision,
            binding.TransportRevision,
            attempt.Id,
            attempt.Revision);
    }
}
