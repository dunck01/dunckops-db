using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public sealed class RemotePostgresBackupConfiguration : IEntityTypeConfiguration<RemotePostgresBackup>
{
    public void Configure(EntityTypeBuilder<RemotePostgresBackup> b)
    {
        b.ToTable("remote_postgres_backups", t =>
        {
            t.HasCheckConstraint("ck_remote_pg_backup_state", "\"State\" IN ('queued','dispatching','running','completed','failed','reconciliation_required','verification_required')");
            t.HasCheckConstraint("ck_remote_pg_backup_dispatch", "(\"State\" = 'queued' AND \"DispatchedAtUtc\" IS NULL) OR (\"State\" <> 'queued' AND \"DispatchedAtUtc\" IS NOT NULL)");
            t.HasCheckConstraint("ck_remote_pg_backup_proof", "\"State\" <> 'completed' OR (\"ManifestSha256\" IS NOT NULL AND \"SizeBytes\" IS NOT NULL AND \"SizeBytes\" > 0 AND \"FileCount\" IS NOT NULL AND \"FileCount\" > 0 AND \"CompletedAtUtc\" IS NOT NULL AND \"VolumeName\" IS NOT NULL AND \"RuntimeContainerId\" IS NOT NULL)");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Revision).IsConcurrencyToken();
        b.Property(x => x.SourceContainerId).HasMaxLength(64).IsRequired();
        b.Property(x => x.RuntimeContainerId).HasMaxLength(64);
        b.Property(x => x.VolumeName).HasMaxLength(128);
        b.Property(x => x.ManifestSha256).HasMaxLength(64);
        b.Property(x => x.FixtureChecksumMd5).HasMaxLength(32);
        b.Property(x => x.State).HasMaxLength(32).IsRequired();
        b.Property(x => x.Image).HasMaxLength(512).IsRequired();
        b.Property(x => x.Major).HasMaxLength(2).IsRequired();
        // An uncertain result holds the source slot until an explicit read-only reconciliation proves a terminal state.
        b.HasIndex(x => new { x.CompanyId, x.ProvisionId }).IsUnique()
            .HasFilter("\"State\" IN ('queued','dispatching','running','reconciliation_required')");
        b.HasIndex(x => new { x.State, x.CreatedAt });
        b.HasOne<RemotePostgresProvision>().WithMany().HasForeignKey(x => x.ProvisionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ServerAgentBinding>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ServerId, x.BindingId })
            .HasPrincipalKey(x => new { x.CompanyId, x.ServerId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class RemotePostgresBackupWorkerHeartbeatConfiguration : IEntityTypeConfiguration<RemotePostgresBackupWorkerHeartbeat>
{
    public void Configure(EntityTypeBuilder<RemotePostgresBackupWorkerHeartbeat> b)
    {
        b.ToTable("remote_postgres_backup_worker_heartbeat", t => t.HasCheckConstraint("ck_remote_pg_backup_worker_id", "\"Id\" = 1"));
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
    }
}
