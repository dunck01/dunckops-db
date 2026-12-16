using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Interfaces;

public interface IServerAgentDbContext
{
    DbSet<ServerAgentWorkflow> ServerAgentWorkflows { get; }
    DbSet<ServerConnectionObservation> ServerConnectionObservations { get; }
    void DetachWorkflow(ServerAgentWorkflow workflow);
    void DiscardPendingWorkflowChanges();
    DbSet<ServerAgentBinding> ServerAgentBindings { get; }
    DbSet<ServerAgentCredential> ServerAgentCredentials { get; }
    DbSet<ServerAgentPreparationAttempt> ServerAgentPreparationAttempts { get; }
    DbSet<RemotePostgresProvision> RemotePostgresProvisions { get; }
    DbSet<RemotePostgresBackup> RemotePostgresBackups { get; }
    DbSet<RemotePostgresRestore> RemotePostgresRestores { get; }
    DbSet<RemotePostgresProtection> RemotePostgresProtections { get; }
    DbSet<RemotePostgresArchive> RemotePostgresArchives { get; }
    DbSet<RemotePostgresRecovery> RemotePostgresRecoveries { get; }
    DbSet<RemotePostgresStandby> RemotePostgresStandbys { get; }
    DbSet<RemotePostgresRetentionPolicy> RemotePostgresRetentionPolicies { get; }
    DbSet<RemotePostgresRetentionAction> RemotePostgresRetentionActions { get; }
    DbSet<RemotePostgresBackupWorkerHeartbeat> RemotePostgresBackupWorkerHeartbeats { get; }
    Task<int> SaveChangesAsync(CancellationToken cancellationToken);
    void DetachReservation(ServerAgentBinding binding, ServerAgentCredential credential);
    void DetachBinding(ServerAgentBinding binding);
    void DetachAttempt(ServerAgentPreparationAttempt attempt);
    bool IsUniqueViolation(DbUpdateException exception);
    Task<bool> RelocateTransportAsync(Server server, ServerAgentBinding binding, ServerBootstrapOperation bootstrap,
        ServerAgentPreparationAttempt attempt, Guid userId, string sshCiphertext, string agentCiphertext, string host, int port, CancellationToken ct);
}
