using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public class RestoreJobConfiguration : IEntityTypeConfiguration<RestoreJob>
{
    public void Configure(EntityTypeBuilder<RestoreJob> builder)
    {
        builder.ToTable("restore_jobs");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.CompanyId).HasColumnName("company_id");
        builder.Property(x => x.SourceDatabaseId).HasColumnName("source_database_id");
        builder.Property(x => x.SourceBackupId).HasColumnName("source_backup_id");
        builder.Property(x => x.TargetDatabaseId).HasColumnName("target_database_id");
        builder.Property(x => x.RestorePoint).HasColumnName("restore_point");
        builder.Property(x => x.Status).HasColumnName("status");
        builder.Property(x => x.ErrorMessage).HasColumnName("error_message");
        builder.Property(x => x.Logs).HasColumnName("logs");
        builder.Property(x => x.Attempts).HasColumnName("attempts");
        builder.Property(x => x.LockedAt).HasColumnName("locked_at");
        builder.Property(x => x.LockedBy).HasColumnName("locked_by");
        builder.Property(x => x.LockExpiresAt).HasColumnName("lock_expires_at");
        builder.Property(x => x.RequestedBy).HasColumnName("requested_by");
        builder.Property(x => x.UserId).HasColumnName("user_id");
        builder.Property(x => x.ApiKeyId).HasColumnName("api_key_id");
        builder.Property(x => x.CorrelationId).HasColumnName("correlation_id");
        builder.Property(x => x.DurationMs).HasColumnName("duration_ms");
        builder.Property(x => x.IsValidation).HasColumnName("is_validation");
        builder.Property(x => x.IsClone).HasColumnName("is_clone");
        builder.Property(x => x.ValidationResult).HasColumnName("validation_result");
        builder.Property(x => x.TargetName).HasColumnName("target_name");
        builder.Property(x => x.TargetConnectionSecretId).HasColumnName("target_connection_secret_id");
        builder.Property(x => x.TargetDataDirectory).HasColumnName("target_data_directory");
        builder.Property(x => x.SourceDataDirectory).HasColumnName("source_data_directory");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.StartedAt).HasColumnName("started_at");
        builder.Property(x => x.CompletedAt).HasColumnName("completed_at");
    }
}
