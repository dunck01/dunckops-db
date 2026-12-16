using DunckOps.Application.Jobs;
using DunckOps.Infrastructure.Services;
using Hangfire;

namespace DunckOps.Infrastructure;

public static class RecurringJobRegistration
{
    public static void RegisterOperationalJobs(this IRecurringJobManager jobs)
    {
        jobs.AddOrUpdate<RestoreDrillJob>("restore-drill", j => j.ExecuteAsync(CancellationToken.None), Cron.Daily);
        jobs.AddOrUpdate<BackupIntegrityReconciliationJob>("backup-integrity-reconciliation", j => j.ExecuteAsync(CancellationToken.None), "17 * * * *");
        jobs.AddOrUpdate<OperationalHealthCheckJob>("operational-health-check", j => j.ExecuteAsync(CancellationToken.None), "*/5 * * * *");
        jobs.AddOrUpdate<DatabaseMetricsCollectorJob>("database-metrics-collector", j => j.ExecuteAsync(CancellationToken.None), "*/5 * * * *");
        jobs.AddOrUpdate<QueryPerformanceCollectorJob>("query-performance-collector", j => j.ExecuteAsync(CancellationToken.None), "*/5 * * * *");
        jobs.AddOrUpdate<PitrGapScannerJob>("pitr-gap-scanner", j => j.ExecuteAsync(CancellationToken.None), "*/5 * * * *");
        jobs.AddOrUpdate<StorageReplicationJob>("storage-replication", "replication", j => j.ExecuteAsync(CancellationToken.None), "*/10 * * * *");
        jobs.AddOrUpdate<DunckopsLocalBackupJob>("dunckops-local-backup", j => j.ExecuteAsync(CancellationToken.None), Cron.Daily);
        jobs.AddOrUpdate<BackupPolicySchedulerJob>("backup-policy-scheduler", j => j.ExecuteAsync(CancellationToken.None), "* * * * *");
        jobs.AddOrUpdate<BackupRetentionJob>("backup-retention", j => j.ExecuteAsync(CancellationToken.None), "7 * * * *");
        jobs.AddOrUpdate<EngineJobExecutor>("engine-job-reconciliation", j => j.ReconcileAsync(CancellationToken.None), "* * * * *");
        jobs.AddOrUpdate<EngineJobExecutor>("engine-artifact-retention", j => j.ApplyRetentionAsync(CancellationToken.None), "7 * * * *");
        jobs.AddOrUpdate<EngineInitialProtectionJobs>("engine-initial-protection-reconciliation", j => j.ReconcileAsync(CancellationToken.None), "* * * * *");
        // Every 2 min: a chain broken by DDL/restart is renewed within minutes (one collection-status call per active source).
        jobs.AddOrUpdate<EngineInitialProtectionJobs>("cassandra-collection-reconciliation", j => j.ReconcileCassandraCollections(CancellationToken.None), "*/2 * * * *");
        jobs.AddOrUpdate<DunckOps.Infrastructure.Services.LogicalBackupService>("logical-backup-scheduler", j => j.ScheduleAsync(CancellationToken.None), "*/5 * * * *");
        jobs.AddOrUpdate<EngineInitialProtectionJobs>("native-restore-verification", j => j.ScheduleVerificationsAsync(CancellationToken.None), "* * * * *");
        // SQL Server was removed; installs upgraded from older releases still store these schedules.
        jobs.RemoveIfExists("sqlserver-collector-maintenance");
        jobs.RemoveIfExists("sqlserver-provisioning-reconciliation");
        // Commercial licensing was removed (open source); installs upgraded from older releases still store this schedule.
        jobs.RemoveIfExists("license-validation");
    }
}
