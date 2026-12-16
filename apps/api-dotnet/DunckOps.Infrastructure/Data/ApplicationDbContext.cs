using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using DunckOps.Application.Interfaces;

namespace DunckOps.Infrastructure.Data;

public partial class ApplicationDbContext : DbContext, IEngineDbContext, IServerBootstrapDbContext, IServerAgentDbContext, IPostgresEvidenceDbContext
{
    private const long AuditHashChainLockKey = 819324657112L;
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options) { }


    public DbSet<Company> Companies { get; set; }
    public DbSet<EngineHost> EngineHosts { get; set; }
    public DbSet<EngineSource> EngineSources { get; set; }
    public DbSet<EngineOperationExecution> EngineOperationExecutions { get; set; }
    public DbSet<EngineSnapshot> EngineSnapshots { get; set; }
    public DbSet<EngineSnapshotReplica> EngineSnapshotReplicas { get; set; }
    public DbSet<EngineArtifactLease> EngineArtifactLeases { get; set; }
    public DbSet<EngineActor> EngineActors { get; set; }
    public DbSet<User> Users { get; set; }
    public DbSet<AuthSession> AuthSessions { get; set; }
    public DbSet<PasswordResetToken> PasswordResetTokens { get; set; }
    public DbSet<CompanyMember> CompanyMembers { get; set; }
    public DbSet<ApiKey> ApiKeys { get; set; }
    public DbSet<DatabaseAccess> DatabaseAccesss { get; set; }
    public DbSet<Project> Projects { get; set; }
    public DbSet<StorageConfig> StorageConfigs { get; set; }
    public DbSet<Server> Servers { get; set; }
    public DbSet<ServerBootstrapOperation> ServerBootstrapOperations { get; set; }
    public DbSet<ServerAgentBinding> ServerAgentBindings { get; set; }
    public DbSet<ServerAgentCredential> ServerAgentCredentials { get; set; }
    public DbSet<ServerAgentPreparationAttempt> ServerAgentPreparationAttempts { get; set; }
    public DbSet<ServerAgentWorkflow> ServerAgentWorkflows { get; set; }
    public DbSet<ServerAccessRecoveryReceipt> ServerAccessRecoveryReceipts { get; set; }
    public DbSet<ServerConnectionObservation> ServerConnectionObservations { get; set; }
    public DbSet<RemotePostgresProvision> RemotePostgresProvisions { get; set; }
    public DbSet<RemotePostgresBackup> RemotePostgresBackups { get; set; }
    public DbSet<RemotePostgresRestore> RemotePostgresRestores { get; set; }
    public DbSet<RemotePostgresProtection> RemotePostgresProtections { get; set; }
    public DbSet<RemotePostgresArchive> RemotePostgresArchives { get; set; }
    public DbSet<RemotePostgresRecovery> RemotePostgresRecoveries { get; set; }
    public DbSet<RemotePostgresStandby> RemotePostgresStandbys { get; set; }
    public DbSet<RemotePostgresRetentionPolicy> RemotePostgresRetentionPolicies { get; set; }
    public DbSet<RemotePostgresRetentionAction> RemotePostgresRetentionActions { get; set; }
    public DbSet<RemotePostgresBackupWorkerHeartbeat> RemotePostgresBackupWorkerHeartbeats { get; set; }
    public DbSet<DatabaseInstance> DatabaseInstances { get; set; }
    public DbSet<Secret> Secrets { get; set; }
    public DbSet<Backup> Backups { get; set; }
    public DbSet<RestoreJob> RestoreJobs { get; set; }
    public DbSet<JobExecution> JobExecutions { get; set; }
    public DbSet<JobLogEvent> JobLogEvents { get; set; }
    public DbSet<BackupPolicy> BackupPolicys { get; set; }
    public DbSet<MetricSnapshot> MetricSnapshots { get; set; }
    public DbSet<HostMetricSnapshot> HostMetricSnapshots { get; set; }
    public DbSet<Alert> Alerts { get; set; }
    public DbSet<AuditLog> AuditLogs { get; set; }
    public DbSet<DockerAuditLog> DockerAuditLogs { get; set; }
    public DbSet<UserInvite> UserInvites { get; set; }
    public DbSet<NotificationSettings> NotificationSettings { get; set; }
    public DbSet<PitrGap> PitrGaps { get; set; }
    public DbSet<QueryPerformanceSnapshot> QueryPerformanceSnapshots { get; set; }
    public DbSet<NotificationLog> NotificationLogs { get; set; }
    public DbSet<WalArchiveArtifact> WalArchiveArtifacts { get; set; }
    public DbSet<BackupArtifact> BackupArtifacts { get; set; }
    public DbSet<LogicalBackup> LogicalBackups { get; set; }
    public DbSet<PostgresBackupEvidence> PostgresBackupEvidence { get; set; }
    public DbSet<PostgresWalEvidence> PostgresWalEvidence { get; set; }

    public void Detach(ServerBootstrapOperation operation) => Entry(operation).State = EntityState.Detached;
    public void DetachBinding(ServerAgentBinding binding) => Entry(binding).State = EntityState.Detached;
    public void DetachAttempt(ServerAgentPreparationAttempt attempt) => Entry(attempt).State = EntityState.Detached;
    public void DetachWorkflow(ServerAgentWorkflow workflow) => Entry(workflow).State = EntityState.Detached;
    public void DiscardPendingWorkflowChanges()
    {
        foreach (var entry in ChangeTracker.Entries().Where(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted &&
            x.Entity is ServerAgentWorkflow or ServerConnectionObservation or ServerAgentBinding or ServerAgentPreparationAttempt or ServerAgentCredential or Secret).ToList())
            entry.State = EntityState.Detached;
    }
    public void DetachReservation(ServerAgentBinding binding, ServerAgentCredential credential)
    {
        Entry(binding).State = EntityState.Detached;
        Entry(credential).State = EntityState.Detached;
    }
    public bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation };

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ApplicationDbContext).Assembly);
        modelBuilder.Entity<Secret>().Property(x => x.EncryptedValue).IsConcurrencyToken();
        modelBuilder.Entity<ServerAgentCredential>().Property(x => x.EncryptedValue).IsConcurrencyToken();

        modelBuilder.Entity<Company>().HasOne(x => x.CoolifyApiKeySecret).WithMany(x => x.CompanyCoolifyApiKeyReferences).HasForeignKey(x => x.CoolifyApiKeySecretId);
        modelBuilder.Entity<Server>().HasOne(x => x.SshKeySecret).WithMany(x => x.ServerSSHKeyReferences).HasForeignKey(x => x.SshKeySecretId);
        modelBuilder.Entity<Server>().HasOne(x => x.SshPasswordSecret).WithMany(x => x.ServerSSHPasswordReferences).HasForeignKey(x => x.SshPasswordSecretId);
        modelBuilder.Entity<StorageConfig>().HasOne(x => x.AccessKeySecret).WithMany(x => x.StorageAccessKeyReferences).HasForeignKey(x => x.AccessKeySecretId);
        modelBuilder.Entity<StorageConfig>().HasOne(x => x.SecretKeySecret).WithMany(x => x.StorageSecretKeyReferences).HasForeignKey(x => x.SecretKeySecretId);
        modelBuilder.Entity<DatabaseInstance>().HasOne(x => x.ConnectionSecret).WithMany(x => x.DatabaseConnections).HasForeignKey(x => x.ConnectionSecretId);
        modelBuilder.Entity<DatabaseInstance>().HasOne(x => x.ClonedFrom).WithMany(x => x.Clones).HasForeignKey(x => x.ClonedFromId);
        modelBuilder.Entity<DatabaseInstance>().HasOne(x => x.LineageRoot).WithMany(x => x.LineageBranches).HasForeignKey(x => x.LineageRootId);
        modelBuilder.Entity<DatabaseInstance>().HasOne(x => x.PromotedFrom).WithMany(x => x.Promotions).HasForeignKey(x => x.PromotedFromId);
        modelBuilder.Entity<RestoreJob>().HasOne(x => x.SourceDatabase).WithMany(x => x.RestoreSources).HasForeignKey(x => x.SourceDatabaseId);
        modelBuilder.Entity<RestoreJob>().HasOne(x => x.TargetDatabase).WithMany(x => x.RestoreTargets).HasForeignKey(x => x.TargetDatabaseId);
        modelBuilder.Entity<AuthSession>().HasOne(x => x.RotatedFrom).WithMany(x => x.Rotations).HasForeignKey(x => x.RotatedFromId);
    }

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var hasNewAuditLogs = ChangeTracker.Entries<AuditLog>().Any(entry => entry.State == EntityState.Added);
        if (!hasNewAuditLogs)
        {
            return await base.SaveChangesAsync(cancellationToken);
        }

        IDbContextTransaction? auditTransaction = null;
        try
        {
            if (Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
            {
                if (Database.CurrentTransaction == null)
                {
                    auditTransaction = await Database.BeginTransactionAsync(cancellationToken);
                }

                await Database.ExecuteSqlRawAsync(
                    $"SELECT pg_advisory_xact_lock({AuditHashChainLockKey})",
                    cancellationToken);
            }

            await SignNewAuditLogsAsync(cancellationToken);
            var saved = await base.SaveChangesAsync(cancellationToken);
            if (auditTransaction != null)
            {
                await auditTransaction.CommitAsync(cancellationToken);
            }

            return saved;
        }
        catch
        {
            if (auditTransaction != null)
            {
                await auditTransaction.RollbackAsync(CancellationToken.None);
            }

            throw;
        }
        finally
        {
            if (auditTransaction != null)
            {
                await auditTransaction.DisposeAsync();
            }
        }
    }

    private async Task SignNewAuditLogsAsync(CancellationToken cancellationToken)
    {
        var newLogs = ChangeTracker.Entries<AuditLog>()
            .Where(e => e.State == EntityState.Added)
            .Select(e => e.Entity)
            .ToList();

        if (!newLogs.Any()) return;

        var chainStates = new Dictionary<Guid, (string Hash, DateTime CreatedAt)>();
        foreach (var log in newLogs.OrderBy(item => item.CreatedAt).ThenBy(item => item.Id))
        {
            var chainKey = log.CompanyId ?? Guid.Empty;
            string previousHash = "GENESIS";
            DateTime? previousTimestamp = null;

            if (chainStates.TryGetValue(chainKey, out var chainState))
            {
                previousHash = chainState.Hash;
                previousTimestamp = chainState.CreatedAt;
            }
            else
            {
                var companyId = log.CompanyId;
                var lastLog = await AuditLogs
                    .AsNoTracking()
                    .Where(item => item.CompanyId == companyId && item.Hash != null)
                    .OrderByDescending(item => item.CreatedAt)
                    .ThenByDescending(item => item.Id)
                    .FirstOrDefaultAsync(cancellationToken);

                if (lastLog != null)
                {
                    previousHash = lastLog.Hash!;
                    previousTimestamp = lastLog.CreatedAt;
                }
            }

            if (previousTimestamp.HasValue)
            {
                log.EnsureCreatedAfter(previousTimestamp.Value);
            }

            log.PreviousHash = previousHash;
            log.Hash = ComputeHashForAuditLog(log);
            chainStates[chainKey] = (log.Hash, log.CreatedAt);
        }
    }

    private static string ComputeHashForAuditLog(AuditLog log)
    {
        var payload = $"{log.PreviousHash}|{log.Id}|{log.CompanyId}|{log.UserId}|{log.Action}|{log.EntityType}|{log.EntityId}|{log.Metadata}|{log.CreatedAt.Ticks}";
        
        using var sha256 = System.Security.Cryptography.SHA256.Create();
        var bytes = System.Text.Encoding.UTF8.GetBytes(payload);
        var hashBytes = sha256.ComputeHash(bytes);
        return Convert.ToHexString(hashBytes).ToLowerInvariant();
    }
}
