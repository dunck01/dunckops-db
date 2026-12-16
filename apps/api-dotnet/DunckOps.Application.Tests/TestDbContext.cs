using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Tests;

public class TestDbContext : DbContext, IApplicationDbContext
{
    public DbSet<DatabaseInstance> DatabaseInstances { get; set; }
    public DbSet<Backup> Backups { get; set; }
    public DbSet<Project> Projects { get; set; }
    public DbSet<Company> Companies { get; set; }
    public DbSet<User> Users { get; set; }
    public DbSet<CompanyMember> CompanyMembers { get; set; }
    public DbSet<AuthSession> AuthSessions { get; set; }
    public DbSet<DatabaseAccess> DatabaseAccesss { get; set; }
    public DbSet<StorageConfig> StorageConfigs { get; set; }
    public DbSet<AuditLog> AuditLogs { get; set; }
    public DbSet<DockerAuditLog> DockerAuditLogs { get; set; }
    public DbSet<UserInvite> UserInvites { get; set; }
    public DbSet<Server> Servers { get; set; }
    public DbSet<RestoreJob> RestoreJobs { get; set; }
    public DbSet<JobExecution> JobExecutions { get; set; }
    public DbSet<JobLogEvent> JobLogEvents { get; set; }
    public DbSet<BackupPolicy> BackupPolicys { get; set; }
    public DbSet<Alert> Alerts { get; set; }
    public DbSet<MetricSnapshot> MetricSnapshots { get; set; }
    public DbSet<HostMetricSnapshot> HostMetricSnapshots { get; set; }
    public DbSet<Secret> Secrets { get; set; }
    public DbSet<NotificationSettings> NotificationSettings { get; set; }
    public DbSet<PitrGap> PitrGaps { get; set; }
    public DbSet<QueryPerformanceSnapshot> QueryPerformanceSnapshots { get; set; }
    public DbSet<NotificationLog> NotificationLogs { get; set; }
    public DbSet<WalArchiveArtifact> WalArchiveArtifacts { get; set; }
    public DbSet<BackupArtifact> BackupArtifacts { get; set; }
    public DbSet<LogicalBackup> LogicalBackups { get; set; }

    public TestDbContext(DbContextOptions<TestDbContext> options) : base(options) { }

    public static TestDbContext Create()
    {
        var options = new DbContextOptionsBuilder<TestDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        return new TestDbContext(options);
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        return base.SaveChangesAsync(cancellationToken);
    }
}
