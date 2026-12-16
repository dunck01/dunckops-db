using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public sealed class RemotePostgresRecoveryConfiguration : IEntityTypeConfiguration<RemotePostgresRecovery>
{
    public void Configure(EntityTypeBuilder<RemotePostgresRecovery> b)
    {
        b.ToTable("remote_postgres_recoveries", t =>
        {
            t.HasCheckConstraint("ck_remote_pg_recovery_state", "\"State\" IN ('queued','dispatching','running','completed','failed','reconciliation_required','verification_required')");
            t.HasCheckConstraint("ck_remote_pg_recovery_dispatch", "(\"State\" = 'queued' AND \"DispatchedAtUtc\" IS NULL) OR (\"State\" <> 'queued' AND \"DispatchedAtUtc\" IS NOT NULL)");
            t.HasCheckConstraint("ck_remote_pg_recovery_completed", "\"State\" <> 'completed' OR (\"CompletedAtUtc\" IS NOT NULL AND \"TargetContainerId\" IS NOT NULL AND \"TargetPort\" > 0 AND \"TargetVolumeName\" IS NOT NULL AND \"ReplayLsn\" IS NOT NULL)");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Revision).IsConcurrencyToken();
        b.Property(x => x.State).HasMaxLength(32);
        b.Property(x => x.TargetName).HasMaxLength(63);
        b.Property(x => x.Image).HasMaxLength(512);
        b.Property(x => x.Major).HasMaxLength(2);
        b.Property(x => x.RecoveryTargetLsn).HasMaxLength(32);
        b.Property(x => x.ReplayLsn).HasMaxLength(32);
        b.Property(x => x.TargetContainerId).HasMaxLength(64);
        b.Property(x => x.TargetVolumeName).HasMaxLength(128);
        b.Property(x => x.EncryptedPassword).HasMaxLength(4096);
        b.Property(x => x.ProofJson).HasMaxLength(8192);
        b.HasIndex(x => new { x.CompanyId, x.ProvisionId }).IsUnique()
            .HasFilter("\"State\" IN ('queued','dispatching','running','reconciliation_required')");
        b.HasOne<RemotePostgresProvision>().WithMany().HasForeignKey(x => x.ProvisionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<RemotePostgresProtection>().WithMany().HasForeignKey(x => x.ProtectionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<RemotePostgresBackup>().WithMany().HasForeignKey(x => x.BackupId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<RemotePostgresArchive>().WithMany().HasForeignKey(x => x.ArchiveId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class RemotePostgresStandbyConfiguration : IEntityTypeConfiguration<RemotePostgresStandby>
{
    public void Configure(EntityTypeBuilder<RemotePostgresStandby> b)
    {
        b.ToTable("remote_postgres_standbys", t =>
        {
            t.HasCheckConstraint("ck_remote_pg_standby_state", "\"State\" IN ('queued','dispatching','running','replaying','promoted','failed','reconciliation_required','verification_required')");
            t.HasCheckConstraint("ck_remote_pg_standby_dispatch", "(\"State\" = 'queued' AND \"DispatchedAtUtc\" IS NULL) OR (\"State\" <> 'queued' AND \"DispatchedAtUtc\" IS NOT NULL)");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Revision).IsConcurrencyToken();
        b.Property(x => x.State).HasMaxLength(32);
        b.Property(x => x.TargetName).HasMaxLength(63);
        b.Property(x => x.Image).HasMaxLength(512);
        b.Property(x => x.Major).HasMaxLength(2);
        b.Property(x => x.ReplayLsn).HasMaxLength(32);
        b.Property(x => x.TargetContainerId).HasMaxLength(64);
        b.Property(x => x.TargetVolumeName).HasMaxLength(128);
        b.Property(x => x.StagedWalJson).HasMaxLength(8192);
        b.Property(x => x.EncryptedPassword).HasMaxLength(4096);
        b.HasIndex(x => new { x.CompanyId, x.ProvisionId }).IsUnique()
            .HasFilter("\"State\" IN ('queued','dispatching','running','replaying','reconciliation_required')");
        b.HasOne<RemotePostgresProvision>().WithMany().HasForeignKey(x => x.ProvisionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<RemotePostgresProtection>().WithMany().HasForeignKey(x => x.ProtectionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<RemotePostgresBackup>().WithMany().HasForeignKey(x => x.BackupId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<RemotePostgresArchive>().WithMany().HasForeignKey(x => x.ArchiveId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class RemotePostgresRetentionPolicyConfiguration : IEntityTypeConfiguration<RemotePostgresRetentionPolicy>
{
    public void Configure(EntityTypeBuilder<RemotePostgresRetentionPolicy> b)
    {
        b.ToTable("remote_postgres_retention_policies", t =>
        {
            t.HasCheckConstraint("ck_remote_pg_retention_keep", "\"KeepVerifiedBases\" BETWEEN 1 AND 30");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Revision).IsConcurrencyToken();
        b.HasIndex(x => new { x.CompanyId, x.ProvisionId }).IsUnique();
        b.HasOne<RemotePostgresProvision>().WithMany().HasForeignKey(x => x.ProvisionId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class RemotePostgresRetentionActionConfiguration : IEntityTypeConfiguration<RemotePostgresRetentionAction>
{
    public void Configure(EntityTypeBuilder<RemotePostgresRetentionAction> b)
    {
        b.ToTable("remote_postgres_retention_actions", t =>
        {
            t.HasCheckConstraint("ck_remote_pg_retention_action_state", "\"State\" IN ('queued','dispatching','deleted','deletion_blocked','reconciliation_required')");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Revision).IsConcurrencyToken();
        b.Property(x => x.State).HasMaxLength(32);
        b.Property(x => x.ResultCode).HasMaxLength(64);
        b.HasIndex(x => new { x.CompanyId, x.ArchiveId }).IsUnique().HasFilter("\"State\" <> 'deleted'");
        b.HasOne<RemotePostgresArchive>().WithMany().HasForeignKey(x => x.ArchiveId).OnDelete(DeleteBehavior.Restrict);
    }
}
