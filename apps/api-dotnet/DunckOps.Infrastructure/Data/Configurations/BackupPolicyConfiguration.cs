using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public class BackupPolicyConfiguration : IEntityTypeConfiguration<BackupPolicy>
{
    public void Configure(EntityTypeBuilder<BackupPolicy> builder)
    {
        builder.ToTable("backup_policies");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.CompanyId).HasColumnName("company_id");
        builder.Property(x => x.ProjectId).HasColumnName("project_id");
        builder.Property(x => x.DatabaseInstanceId).HasColumnName("database_instance_id");
        builder.Property(x => x.Schedule).HasColumnName("schedule");
        builder.Property(x => x.RetentionMode).HasColumnName("retention_mode");
        builder.Property(x => x.RetentionValue).HasColumnName("retention_value");
        builder.Property(x => x.GfsDaily).HasColumnName("gfs_daily");
        builder.Property(x => x.GfsWeekly).HasColumnName("gfs_weekly");
        builder.Property(x => x.GfsMonthly).HasColumnName("gfs_monthly");
        builder.Property(x => x.GfsHourly).HasColumnName("gfs_hourly");
        builder.Property(x => x.GfsYearly).HasColumnName("gfs_yearly");
        builder.Property(x => x.MaxBackupMiB).HasColumnName("max_backup_mib");
        builder.Property(x => x.PitrEnabled).HasColumnName("pitr_enabled");
        builder.Property(x => x.WalIntervalSeconds).HasColumnName("wal_interval_seconds");
        builder.Property(x => x.AutoHealOnValidationFailure).HasColumnName("auto_heal_on_validation_failure").HasDefaultValue(true);
        builder.Property(x => x.LastEnqueuedAt).HasColumnName("last_enqueued_at");
        builder.Property(x => x.LastRetentionAt).HasColumnName("last_retention_at");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");
    }
}
