using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public sealed class LogicalBackupConfiguration : IEntityTypeConfiguration<LogicalBackup>
{
    public void Configure(EntityTypeBuilder<LogicalBackup> builder)
    {
        builder.ToTable("logical_backups");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.CompanyId).HasColumnName("company_id");
        builder.Property(x => x.DatabaseInstanceId).HasColumnName("database_instance_id");
        builder.Property(x => x.StorageConfigId).HasColumnName("storage_config_id");
        builder.Property(x => x.Engine).HasColumnName("engine").HasMaxLength(32);
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(32);
        builder.Property(x => x.Trigger).HasColumnName("trigger").HasMaxLength(32);
        builder.Property(x => x.ObjectKey).HasColumnName("object_key").HasMaxLength(1000);
        builder.Property(x => x.EncryptedDataKey).HasColumnName("encrypted_data_key");
        builder.Property(x => x.PlainBytes).HasColumnName("plain_bytes");
        builder.Property(x => x.CipherBytes).HasColumnName("cipher_bytes");
        builder.Property(x => x.PlainSha256).HasColumnName("plain_sha256").HasMaxLength(64);
        builder.Property(x => x.CipherSha256).HasColumnName("cipher_sha256").HasMaxLength(64);
        builder.Property(x => x.ObjectVersionId).HasColumnName("object_version_id").HasMaxLength(255);
        builder.Property(x => x.SourceManifestJson).HasColumnName("source_manifest_json");
        builder.Property(x => x.ServerVersion).HasColumnName("server_version").HasMaxLength(100);
        builder.Property(x => x.StartedAt).HasColumnName("started_at");
        builder.Property(x => x.CompletedAt).HasColumnName("completed_at");
        builder.Property(x => x.ErrorCode).HasColumnName("error_code").HasMaxLength(100);
        builder.Property(x => x.VerificationStatus).HasColumnName("verification_status").HasMaxLength(32);
        builder.Property(x => x.VerifiedAt).HasColumnName("verified_at");
        builder.Property(x => x.VerificationJson).HasColumnName("verification_json");
        builder.Property(x => x.IsActive).HasColumnName("is_active");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        builder.HasOne(x => x.DatabaseInstance).WithMany().HasForeignKey(x => x.DatabaseInstanceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.CompanyId, x.DatabaseInstanceId, x.CreatedAt });
    }
}
