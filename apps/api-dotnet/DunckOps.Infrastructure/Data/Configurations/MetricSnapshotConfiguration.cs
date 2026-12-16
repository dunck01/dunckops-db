using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public class MetricSnapshotConfiguration : IEntityTypeConfiguration<MetricSnapshot>
{
    public void Configure(EntityTypeBuilder<MetricSnapshot> builder)
    {
        builder.ToTable("metric_snapshots");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.CompanyId).HasColumnName("company_id");
        builder.Property(x => x.DatabaseInstanceId).HasColumnName("database_instance_id");
        builder.Property(x => x.Connections).HasColumnName("connections");
        builder.Property(x => x.DatabaseSizeBytes).HasColumnName("database_size_bytes");
        builder.Property(x => x.ArchivedWalCount).HasColumnName("archived_wal_count");
        builder.Property(x => x.ArchivedWalBytes).HasColumnName("archived_wal_bytes").HasDefaultValue(0L);
        builder.Property(x => x.FailedWalCount).HasColumnName("failed_wal_count");
        builder.Property(x => x.LastArchivedAt).HasColumnName("last_archived_at");
        builder.Property(x => x.CollectedAt).HasColumnName("collected_at");
    }
}
