using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public sealed class BackupArtifactConfiguration : IEntityTypeConfiguration<BackupArtifact>
{
    public void Configure(EntityTypeBuilder<BackupArtifact> builder)
    {
        builder.ToTable("backup_artifacts");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.CompanyId).HasColumnName("company_id");
        builder.Property(x => x.BackupId).HasColumnName("backup_id");
        builder.Property(x => x.StorageConfigId).HasColumnName("storage_config_id");
        builder.Property(x => x.ObjectKey).HasColumnName("object_key").HasMaxLength(1500);
        builder.Property(x => x.SizeBytes).HasColumnName("size_bytes");
        builder.Property(x => x.Sha256).HasColumnName("sha256").HasMaxLength(64);
        builder.Property(x => x.ChecksumVerifiedAt).HasColumnName("checksum_verified_at");
        builder.Property(x => x.ReplicaStorageConfigId).HasColumnName("replica_storage_config_id");
        builder.Property(x => x.ReplicaVerifiedAt).HasColumnName("replica_verified_at");
        builder.Property(x => x.ReplicationError).HasColumnName("replication_error").HasMaxLength(1000);
        builder.Property(x => x.IsActive).HasColumnName("is_active");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");

        builder.HasIndex(x => new { x.BackupId, x.ObjectKey }).IsUnique();
        builder.HasIndex(x => new { x.StorageConfigId, x.ObjectKey });
        builder.HasIndex(x => new { x.CompanyId, x.BackupId });
        builder.HasOne(x => x.Backup).WithMany(x => x.Artifacts).HasForeignKey(x => x.BackupId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(x => x.Company).WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(x => x.StorageConfig).WithMany().HasForeignKey(x => x.StorageConfigId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(x => x.ReplicaStorageConfig).WithMany().HasForeignKey(x => x.ReplicaStorageConfigId).OnDelete(DeleteBehavior.SetNull);
    }
}
