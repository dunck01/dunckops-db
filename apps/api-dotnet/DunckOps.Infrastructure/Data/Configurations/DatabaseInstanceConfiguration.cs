using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public class DatabaseInstanceConfiguration : IEntityTypeConfiguration<DatabaseInstance>
{
    public void Configure(EntityTypeBuilder<DatabaseInstance> builder)
    {
        builder.ToTable("database_instances");

        builder.HasKey(x => x.Id);
        builder.HasAlternateKey(x => new { x.CompanyId, x.Id });
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.CompanyId).HasColumnName("company_id");
        builder.Property(x => x.ProjectId).HasColumnName("project_id");
        builder.Property(x => x.ServerId).HasColumnName("server_id");
        builder.Property(x => x.Name).HasColumnName("name");
        builder.Property(x => x.Engine).HasColumnName("engine");
        builder.Property(x => x.Version).HasColumnName("version");
        builder.Property(x => x.Host).HasColumnName("host");
        builder.Property(x => x.ContainerId).HasColumnName("container_id").HasMaxLength(64);
        builder.Property(x => x.Port).HasColumnName("port");
        builder.Property(x => x.PublishedBindAddress).HasColumnName("published_bind_address").HasMaxLength(64);
        builder.Property(x => x.PublishedPort).HasColumnName("published_port");
        builder.Property(x => x.PublicAccessEnabled).HasColumnName("public_access_enabled").HasDefaultValue(false);
        builder.Property(x => x.PublicPort).HasColumnName("public_port");
        builder.Property(x => x.PublicAllowedSources).HasColumnName("public_allowed_sources").HasMaxLength(1024);
        builder.Property(x => x.NativeVerificationCron).HasColumnName("native_verification_cron").HasMaxLength(120);
        builder.Property(x => x.NativeScheduleChangedAtUtc).HasColumnName("native_schedule_changed_at_utc");
        builder.Property(x => x.NativeVerificationSchedule).HasColumnName("native_verification_schedule").HasMaxLength(16);
        builder.Property(x => x.NativeGfsDaily).HasColumnName("native_gfs_daily");
        builder.Property(x => x.NativeGfsWeekly).HasColumnName("native_gfs_weekly");
        builder.Property(x => x.NativeGfsMonthly).HasColumnName("native_gfs_monthly");
        builder.Property(x => x.NativeGfsHourly).HasColumnName("native_gfs_hourly");
        builder.Property(x => x.NativeGfsYearly).HasColumnName("native_gfs_yearly");
        builder.Property(x => x.NativeMaxBackupMiB).HasColumnName("native_max_backup_mib");
        builder.Property(x => x.LogicalBackupOnly).HasColumnName("logical_backup_only").HasDefaultValue(false);
        builder.Property(x => x.DatabaseName).HasColumnName("database_name");
        builder.Property(x => x.Status).HasColumnName("status");
        builder.Property(x => x.Provider).HasColumnName("provider");
        builder.Property(x => x.ConnectionSecretId).HasColumnName("connection_secret_id");
        builder.Property(x => x.StorageConfigId).HasColumnName("storage_config_id");
        builder.Property(x => x.BackupEncryptionSecretId).HasColumnName("backup_encryption_secret_id");
        builder.Property(x => x.IsClone).HasColumnName("is_clone");
        builder.Property(x => x.IsTemporary).HasColumnName("is_temporary");
        builder.Property(x => x.ClonedFromId).HasColumnName("cloned_from_id");
        builder.Property(x => x.LineageRootId).HasColumnName("lineage_root_id");
        builder.Property(x => x.IsDefaultBranch).HasColumnName("is_default_branch");
        builder.Property(x => x.IsProtectedBranch).HasColumnName("is_protected_branch");
        builder.Property(x => x.BranchRole).HasColumnName("branch_role");
        builder.Property(x => x.ComputeProfile).HasColumnName("compute_profile");
        builder.Property(x => x.PromotedFromId).HasColumnName("promoted_from_id");
        builder.Property(x => x.PromotedAt).HasColumnName("promoted_at");
        builder.Property(x => x.ApplyDelaySeconds).HasColumnName("apply_delay_seconds");
        builder.Property(x => x.ReplayPaused).HasColumnName("replay_paused");
        builder.Property(x => x.ReplayPausedAt).HasColumnName("replay_paused_at");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");

        builder.HasIndex(x => x.CompanyId);
        builder.HasIndex(x => new { x.CompanyId, x.LineageRootId, x.IsDefaultBranch });

        builder.HasOne(x => x.BackupEncryptionSecret)
            .WithMany()
            .HasForeignKey(x => x.BackupEncryptionSecretId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasOne(x => x.LineageRoot)
            .WithMany(x => x.LineageBranches)
            .HasForeignKey(x => x.LineageRootId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.PromotedFrom)
            .WithMany(x => x.Promotions)
            .HasForeignKey(x => x.PromotedFromId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
