using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using System.Threading;
using System.Threading.Tasks;

namespace DunckOps.Application.Interfaces;

public interface IApplicationDbContext
{
    DbSet<DatabaseInstance> DatabaseInstances { get; }
    DbSet<Backup> Backups { get; }
    DbSet<Project> Projects { get; }
    DbSet<Company> Companies { get; }
    DbSet<User> Users { get; }
    DbSet<CompanyMember> CompanyMembers { get; }
    DbSet<AuthSession> AuthSessions { get; }
    DbSet<DatabaseAccess> DatabaseAccesss { get; }
    DbSet<StorageConfig> StorageConfigs { get; }
    DbSet<AuditLog> AuditLogs { get; }
    DbSet<DockerAuditLog> DockerAuditLogs { get; }
    DbSet<UserInvite> UserInvites { get; }
    DbSet<Server> Servers { get; }
    DbSet<RestoreJob> RestoreJobs { get; }
    DbSet<JobExecution> JobExecutions { get; }
    DbSet<JobLogEvent> JobLogEvents { get; }
    DbSet<BackupPolicy> BackupPolicys { get; }
    DbSet<Alert> Alerts { get; }
    DbSet<MetricSnapshot> MetricSnapshots { get; }
    DbSet<HostMetricSnapshot> HostMetricSnapshots { get; }
    DbSet<Secret> Secrets { get; }
    DbSet<NotificationSettings> NotificationSettings { get; }
    DbSet<PitrGap> PitrGaps { get; }
    DbSet<QueryPerformanceSnapshot> QueryPerformanceSnapshots { get; }
    DbSet<NotificationLog> NotificationLogs { get; }
    DbSet<WalArchiveArtifact> WalArchiveArtifacts { get; }
    DbSet<BackupArtifact> BackupArtifacts { get; }
    DbSet<LogicalBackup> LogicalBackups { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken);
}

// Native PostgreSQL base evidence (WAL-G metadata + stop sentinel), read by the PITR coverage proof.
public interface IPostgresEvidenceDbContext
{
    DbSet<PostgresBackupEvidence> PostgresBackupEvidence { get; }
}
