using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public class WalArchiveArtifactConfiguration : IEntityTypeConfiguration<WalArchiveArtifact>
{
    public void Configure(EntityTypeBuilder<WalArchiveArtifact> builder)
    {
        builder.ToTable("wal_archive_artifacts");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.CompanyId).HasColumnName("company_id");
        builder.Property(x => x.DatabaseInstanceId).HasColumnName("database_instance_id");
        builder.Property(x => x.StorageConfigId).HasColumnName("storage_config_id");
        builder.Property(x => x.ObjectKey).HasColumnName("object_key").HasMaxLength(1024);
        builder.Property(x => x.ObjectVersion).HasColumnName("object_version").HasMaxLength(255);
        builder.Property(x => x.ETag).HasColumnName("etag").HasMaxLength(255);
        builder.Property(x => x.Timeline).HasColumnName("timeline").HasMaxLength(8);
        builder.Property(x => x.Segment).HasColumnName("segment").HasMaxLength(16);
        builder.Property(x => x.SizeBytes).HasColumnName("size_bytes");
        builder.Property(x => x.ObjectLastModifiedAt).HasColumnName("object_last_modified_at");
        builder.Property(x => x.Sha256).HasColumnName("sha256").HasMaxLength(64);
        builder.Property(x => x.ChecksumVerifiedAt).HasColumnName("checksum_verified_at");
        builder.Property(x => x.LastObservedAt).HasColumnName("last_observed_at");
        builder.Property(x => x.ReplicaStorageConfigId).HasColumnName("replica_storage_config_id");
        builder.Property(x => x.ReplicaVerifiedAt).HasColumnName("replica_verified_at");
        builder.Property(x => x.ReplicationError).HasColumnName("replication_error").HasMaxLength(1000);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");

        builder.HasIndex(x => new { x.StorageConfigId, x.ObjectKey }).IsUnique();
        builder.HasIndex(x => new { x.DatabaseInstanceId, x.LastObservedAt });

        builder.HasOne(x => x.Company).WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(x => x.DatabaseInstance).WithMany().HasForeignKey(x => x.DatabaseInstanceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(x => x.StorageConfig).WithMany().HasForeignKey(x => x.StorageConfigId).OnDelete(DeleteBehavior.Cascade);
    }
}
