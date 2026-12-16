using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public sealed class RemotePostgresProtectionConfiguration : IEntityTypeConfiguration<RemotePostgresProtection>
{
    public void Configure(EntityTypeBuilder<RemotePostgresProtection> b)
    {
        b.ToTable("remote_postgres_protection", t =>
        {
            t.HasCheckConstraint("ck_remote_pg_protection_state", "\"State\" IN ('queued','dispatching','collecting','stop_requested','stopped','failed','reconciliation_required','verification_required')");
            t.HasCheckConstraint("ck_remote_pg_protection_dispatch", "(\"State\" = 'queued' AND \"DispatchedAtUtc\" IS NULL) OR (\"State\" <> 'queued' AND \"DispatchedAtUtc\" IS NOT NULL)");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Revision).IsConcurrencyToken();
        b.Property(x => x.State).HasMaxLength(32);
        b.Property(x => x.SourceContainerId).HasMaxLength(64);
        b.Property(x => x.RuntimeContainerId).HasMaxLength(64);
        b.Property(x => x.VolumeName).HasMaxLength(128);
        b.Property(x => x.Image).HasMaxLength(512);
        b.Property(x => x.Major).HasMaxLength(2);
        b.Property(x => x.SystemIdentifier).HasMaxLength(32);
        // Only a receiver proved stopped frees the collection slot; artifacts/volumes are never removed.
        b.HasIndex(x => new { x.CompanyId, x.ProvisionId }).IsUnique().HasFilter("\"State\" NOT IN ('stopped','failed')");
        b.HasOne<RemotePostgresProvision>().WithMany().HasForeignKey(x => x.ProvisionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<StorageConfig>().WithMany().HasForeignKey(x => x.StorageConfigId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class RemotePostgresArchiveConfiguration : IEntityTypeConfiguration<RemotePostgresArchive>
{
    public void Configure(EntityTypeBuilder<RemotePostgresArchive> b)
    {
        b.ToTable("remote_postgres_archives", t =>
        {
            t.HasCheckConstraint("ck_remote_pg_archive_state", "\"State\" IN ('queued','uploading','verified','reconciliation_required','verification_required')");
            t.HasCheckConstraint("ck_remote_pg_archive_kind", "\"Kind\" IN ('wal','base_backup')");
            t.HasCheckConstraint("ck_remote_pg_archive_verified", "\"State\" <> 'verified' OR (\"PlainSha256\" IS NOT NULL AND \"CipherSha256\" IS NOT NULL AND \"PlainBytes\" > 0 AND \"CipherBytes\" > 0 AND \"VerifiedAtUtc\" IS NOT NULL)");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Revision).IsConcurrencyToken();
        b.Property(x => x.Kind).HasMaxLength(16);
        b.Property(x => x.State).HasMaxLength(32);
        b.Property(x => x.NativeName).HasMaxLength(64);
        b.Property(x => x.ObjectKey).HasMaxLength(512);
        b.Property(x => x.BindingSha256).HasMaxLength(64);
        b.Property(x => x.PlainSha256).HasMaxLength(64);
        b.Property(x => x.CipherSha256).HasMaxLength(64);
        b.Property(x => x.StartLsn).HasMaxLength(32);
        b.Property(x => x.EndLsn).HasMaxLength(32);
        b.HasIndex(x => new { x.ProtectionId, x.Kind, x.NativeName }).IsUnique();
        b.HasOne<RemotePostgresProtection>().WithMany().HasForeignKey(x => x.ProtectionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<RemotePostgresBackup>().WithMany().HasForeignKey(x => x.BackupId).OnDelete(DeleteBehavior.Restrict);
    }
}
