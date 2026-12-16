using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public class StorageConfigConfiguration : IEntityTypeConfiguration<StorageConfig>
{
    public void Configure(EntityTypeBuilder<StorageConfig> builder)
    {
        builder.ToTable("storage_configs");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.CompanyId).HasColumnName("company_id");
        builder.Property(x => x.ProjectId).HasColumnName("project_id");
        builder.Property(x => x.Name).HasColumnName("name");
        builder.Property(x => x.Provider).HasColumnName("provider");
        builder.Property(x => x.Endpoint).HasColumnName("endpoint");
        builder.Property(x => x.Bucket).HasColumnName("bucket");
        builder.Property(x => x.Region).HasColumnName("region");
        builder.Property(x => x.HostKeyFingerprint).HasColumnName("host_key_fingerprint").HasMaxLength(64);
        builder.Property(x => x.Prefix).HasColumnName("prefix");
        builder.Property(x => x.AccessKeySecretId).HasColumnName("access_key_secret_id");
        builder.Property(x => x.SecretKeySecretId).HasColumnName("secret_key_secret_id");
        builder.Property(x => x.Status).HasColumnName("status");
        builder.Property(x => x.LastTestedAt).HasColumnName("last_tested_at");
        builder.Property(x => x.ReplicationStorageConfigId).HasColumnName("replication_storage_config_id");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");

        builder.HasOne(x => x.ReplicationStorageConfig)
            .WithMany()
            .HasForeignKey(x => x.ReplicationStorageConfigId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
