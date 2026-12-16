using System.Data;
using System.Data.Common;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Infrastructure.Data;

public partial class ApplicationDbContext
{
    public async Task<bool> RelocateTransportAsync(Server server, ServerAgentBinding binding, ServerBootstrapOperation bootstrap,
        ServerAgentPreparationAttempt attempt, Guid userId, string sshCiphertext, string agentCiphertext, string host, int port, CancellationToken ct)
    {
        // No remote I/O in this transaction. Serialization failures are conflicts, never retried.
        await using var tx = await Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        try
        {
            if (await ServerBootstrapOperations.AsNoTracking().CountAsync(x => x.CompanyId == server.CompanyId && x.ServerId == server.Id, ct) != 1 ||
                !await ServerBootstrapOperations.AsNoTracking().AnyAsync(x => x.Id == bootstrap.Id && x.Revision == bootstrap.Revision &&
                    x.State == ServerBootstrapState.Completed && x.Host == bootstrap.Host && x.SshPort == bootstrap.SshPort &&
                    x.ServiceKeySecretId == bootstrap.ServiceKeySecretId && x.ExpectedFingerprint == bootstrap.ExpectedFingerprint, ct) ||
                !await ServerAgentPreparationAttempts.AsNoTracking().AnyAsync(x => x.Id == attempt.Id && x.IsActive && x.State == "verified" &&
                    x.Revision == attempt.Revision && x.BindingId == binding.Id && x.ExpectedFingerprint == bootstrap.ExpectedFingerprint, ct) ||
                !await Secrets.AsNoTracking().AnyAsync(x => x.Id == bootstrap.ServiceKeySecretId && x.CompanyId == server.CompanyId &&
                    x.IsActive && x.EncryptedValue == sshCiphertext, ct) ||
                !await ServerAgentCredentials.AsNoTracking().AnyAsync(x => x.Id == binding.CredentialId && x.CompanyId == server.CompanyId &&
                    x.IsActive && x.EncryptedValue == agentCiphertext, ct)) return false;
            var bound = await ServerAgentBindings.Where(x => x.Id == binding.Id && x.CompanyId == server.CompanyId && x.ServerId == server.Id &&
                x.AgentInstanceId == binding.AgentInstanceId && x.CredentialId == binding.CredentialId && x.IsActive && x.State == "active" &&
                x.Revision == binding.Revision && x.TransportRevision == binding.TransportRevision &&
                x.VerifiedTransportHost == binding.VerifiedTransportHost && x.VerifiedTransportPort == binding.VerifiedTransportPort)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.VerifiedTransportHost, host).SetProperty(x => x.VerifiedTransportPort, port)
                    .SetProperty(x => x.TransportRevision, x => x.TransportRevision + 1).SetProperty(x => x.UpdatedAt, DateTime.UtcNow), ct);
            if (bound != 1) return false;
            var updated = await Servers.Where(x => x.Id == server.Id && x.CompanyId == server.CompanyId && x.IsActive && x.Host == server.Host &&
                x.SshPort == server.SshPort && x.SshUser == "db-pitr-agent" && x.SshKeySecretId == bootstrap.ServiceKeySecretId &&
                x.HostKeyFingerprint == bootstrap.ExpectedFingerprint)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Host, host).SetProperty(x => x.SshPort, port)
                    .SetProperty(x => x.UpdatedAt, DateTime.UtcNow), ct);
            if (updated != 1) return false;
            AuditLogs.Add(new AuditLog { CompanyId = server.CompanyId, UserId = userId,
                EntityType = "ServerAgentBinding", EntityId = binding.Id, Action = "server.agent.transport.verified",
                Metadata = System.Text.Json.JsonSerializer.Serialize(new { oldHost = server.Host, oldPort = server.SshPort,
                    host, port, bindingId = binding.Id, transportRevision = binding.TransportRevision + 1 }) });
            await SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return true;
        }
        catch (DbException) { return false; }
    }
}
