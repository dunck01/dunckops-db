using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public sealed class RemotePostgresRestoreConfiguration : IEntityTypeConfiguration<RemotePostgresRestore>
{
    public void Configure(EntityTypeBuilder<RemotePostgresRestore> b)
    {
        b.ToTable("remote_postgres_restores", t =>
        {
            t.HasCheckConstraint("ck_remote_pg_restore_state", "\"State\" IN ('queued','dispatching','running','completed','failed','reconciliation_required','verification_required')");
            t.HasCheckConstraint("ck_remote_pg_restore_dispatch", "(\"State\" = 'queued' AND \"DispatchedAtUtc\" IS NULL) OR (\"State\" <> 'queued' AND \"DispatchedAtUtc\" IS NOT NULL)");
            t.HasCheckConstraint("ck_remote_pg_restore_proof", "\"State\" <> 'completed' OR (\"VerifiedManifestSha256\" IS NOT NULL AND \"RestoredBytes\" IS NOT NULL AND \"RestoredBytes\" > 0 AND \"RestoredFileCount\" IS NOT NULL AND \"RestoredFileCount\" > 0 AND \"CompletedAtUtc\" IS NOT NULL AND \"TargetVolumeName\" IS NOT NULL AND \"TargetContainerId\" IS NOT NULL AND \"TargetPort\" IS NOT NULL AND \"ComparisonProof\" IS NOT NULL)");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Revision).IsConcurrencyToken();
        b.Property(x => x.TargetName).HasMaxLength(64).IsRequired();
        b.Property(x => x.Image).HasMaxLength(512).IsRequired();
        b.Property(x => x.Major).HasMaxLength(2).IsRequired();
        b.Property(x => x.State).HasMaxLength(32).IsRequired();
        b.Property(x => x.TargetContainerId).HasMaxLength(64);
        b.Property(x => x.TargetVolumeName).HasMaxLength(128);
        b.Property(x => x.VerifiedManifestSha256).HasMaxLength(64);
        b.Property(x => x.EncryptedPassword).IsRequired();
        b.Property(x => x.ComparisonProof);

        // One active restore at a time for a given source provision slot
        b.HasIndex(x => new { x.CompanyId, x.SourceProvisionId }).IsUnique()
            .HasFilter("\"State\" IN ('queued','dispatching','running','reconciliation_required')");
        b.HasIndex(x => new { x.State, x.CreatedAt });
        b.HasIndex(x => x.BackupId);

        b.HasOne<RemotePostgresBackup>().WithMany().HasForeignKey(x => x.BackupId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<RemotePostgresProvision>().WithMany().HasForeignKey(x => x.SourceProvisionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ServerAgentBinding>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ServerId, x.BindingId })
            .HasPrincipalKey(x => new { x.CompanyId, x.ServerId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}
