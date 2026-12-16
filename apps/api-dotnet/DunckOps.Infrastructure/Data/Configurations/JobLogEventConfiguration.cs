using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public class JobLogEventConfiguration : IEntityTypeConfiguration<JobLogEvent>
{
    public void Configure(EntityTypeBuilder<JobLogEvent> builder)
    {
        builder.ToTable("job_log_events");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.JobExecutionId).HasColumnName("job_execution_id");
        builder.Property(x => x.LogLevel).HasColumnName("log_level");
        builder.Property(x => x.Message).HasColumnName("message");
        builder.Property(x => x.MetadataJson).HasColumnName("metadata_json");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");

        // Relationships
        builder.HasOne(x => x.JobExecution)
            .WithMany(x => x.LogEvents)
            .HasForeignKey(x => x.JobExecutionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
