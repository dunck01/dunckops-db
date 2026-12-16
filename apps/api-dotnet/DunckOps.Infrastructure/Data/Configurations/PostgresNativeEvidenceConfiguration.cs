using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public sealed class PostgresBackupEvidenceConfiguration : IEntityTypeConfiguration<PostgresBackupEvidence>
{
    public void Configure(EntityTypeBuilder<PostgresBackupEvidence> b)
    {
        b.ToTable("postgres_backup_evidence");
        b.HasKey(x => x.Id);
        b.Property(x => x.CollectorVersion).HasMaxLength(64);
        b.Property(x => x.State).HasMaxLength(32);
        b.Property(x => x.ReasonCode).HasMaxLength(96);
        b.Property(x => x.SourceManifestSha256).HasMaxLength(64);
        b.Property(x => x.MetadataObjectKey).HasMaxLength(1500);
        b.Property(x => x.MetadataObjectVersion).HasMaxLength(255);
        b.Property(x => x.MetadataSha256).HasMaxLength(64);
        b.Property(x => x.SentinelObjectKey).HasMaxLength(1500);
        b.Property(x => x.SentinelObjectVersion).HasMaxLength(255);
        b.Property(x => x.SentinelSha256).HasMaxLength(64);
        b.Property(x => x.SystemIdentifier).HasMaxLength(20);
        b.Property(x => x.StartLsn).HasMaxLength(17);
        b.Property(x => x.FinishLsn).HasMaxLength(17);
        b.HasIndex(x => x.BackupId).IsUnique();
        b.HasIndex(x => new { x.CompanyId, x.DatabaseInstanceId, x.StorageConfigId });
        b.HasOne<Backup>().WithMany().HasForeignKey(x => x.BackupId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<DatabaseInstance>().WithMany().HasForeignKey(x => x.DatabaseInstanceId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<StorageConfig>().WithMany().HasForeignKey(x => x.StorageConfigId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class PostgresWalEvidenceConfiguration : IEntityTypeConfiguration<PostgresWalEvidence>
{
    public void Configure(EntityTypeBuilder<PostgresWalEvidence> b)
    {
        b.ToTable("postgres_wal_evidence");
        b.HasKey(x => x.Id);
        b.Property(x => x.CollectorVersion).HasMaxLength(64);
        b.Property(x => x.State).HasMaxLength(32);
        b.Property(x => x.ReasonCode).HasMaxLength(96);
        b.Property(x => x.SourceSha256).HasMaxLength(64);
        b.Property(x => x.ObjectVersion).HasMaxLength(255);
        b.Property(x => x.SystemIdentifier).HasMaxLength(20);
        b.Property(x => x.PageAddressLsn).HasMaxLength(17);
        b.HasIndex(x => x.WalArchiveArtifactId).IsUnique();
        b.HasIndex(x => new { x.CompanyId, x.DatabaseInstanceId, x.StorageConfigId });
        b.HasOne<WalArchiveArtifact>().WithMany().HasForeignKey(x => x.WalArchiveArtifactId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<DatabaseInstance>().WithMany().HasForeignKey(x => x.DatabaseInstanceId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<StorageConfig>().WithMany().HasForeignKey(x => x.StorageConfigId).OnDelete(DeleteBehavior.Cascade);
    }
}
