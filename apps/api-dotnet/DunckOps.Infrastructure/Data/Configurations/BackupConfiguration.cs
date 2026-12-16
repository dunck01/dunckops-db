using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public class BackupConfiguration : IEntityTypeConfiguration<Backup>
{
    public void Configure(EntityTypeBuilder<Backup> builder)
    {
        builder.ToTable("backups");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.CompanyId).HasColumnName("company_id");
        builder.Property(x => x.DatabaseInstanceId).HasColumnName("database_instance_id");
        builder.Property(x => x.StorageConfigId).HasColumnName("storage_config_id");
        builder.Property(x => x.EncryptionSecretId).HasColumnName("encryption_secret_id");
        builder.Property(x => x.BackupName).HasColumnName("backup_name");
        builder.Property(x => x.Type).HasColumnName("type");
        builder.Property(x => x.WalFileName).HasColumnName("wal_file_name");
        builder.Property(x => x.StoragePath).HasColumnName("storage_path");
        builder.Property(x => x.SizeBytes).HasColumnName("size_bytes");
        builder.Property(x => x.Status).HasColumnName("status");
        builder.Property(x => x.ErrorMessage).HasColumnName("error_message");
        builder.Property(x => x.Logs).HasColumnName("logs");
        builder.Property(x => x.Attempts).HasColumnName("attempts");
        builder.Property(x => x.LockedAt).HasColumnName("locked_at");
        builder.Property(x => x.LockedBy).HasColumnName("locked_by");
        builder.Property(x => x.LockExpiresAt).HasColumnName("lock_expires_at");
        builder.Property(x => x.UserId).HasColumnName("user_id");
        builder.Property(x => x.ApiKeyId).HasColumnName("api_key_id");
        builder.Property(x => x.CorrelationId).HasColumnName("correlation_id");
        builder.Property(x => x.DurationMs).HasColumnName("duration_ms");
        builder.Property(x => x.StartedAt).HasColumnName("started_at");
        builder.Property(x => x.CompletedAt).HasColumnName("completed_at");
        builder.Property(x => x.ManifestSha256).HasColumnName("manifest_sha256").HasMaxLength(64);
        builder.Property(x => x.ArtifactCount).HasColumnName("artifact_count");
        builder.Property(x => x.IntegrityVerifiedAt).HasColumnName("integrity_verified_at");
        builder.Property(x => x.IntegrityCheckedAt).HasColumnName("integrity_checked_at");
        builder.Property(x => x.IntegrityError).HasColumnName("integrity_error").HasMaxLength(1000);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");

        builder.HasOne(x => x.EncryptionSecret)
            .WithMany(x => x.BackupEncryptionReferences)
            .HasForeignKey(x => x.EncryptionSecretId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
