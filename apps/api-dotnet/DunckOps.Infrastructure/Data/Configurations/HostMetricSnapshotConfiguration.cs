using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public class HostMetricSnapshotConfiguration : IEntityTypeConfiguration<HostMetricSnapshot>
{
    public void Configure(EntityTypeBuilder<HostMetricSnapshot> builder)
    {
        builder.ToTable("host_metric_snapshots");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.CompanyId).HasColumnName("company_id");
        builder.Property(x => x.CpuUsage).HasColumnName("cpu_usage");
        builder.Property(x => x.MemoryTotal).HasColumnName("memory_total");
        builder.Property(x => x.MemoryUsed).HasColumnName("memory_used");
        builder.Property(x => x.MemoryFree).HasColumnName("memory_free");
        builder.Property(x => x.DiskTotal).HasColumnName("disk_total");
        builder.Property(x => x.DiskUsed).HasColumnName("disk_used");
        builder.Property(x => x.DiskFree).HasColumnName("disk_free");
        builder.Property(x => x.CollectedAt).HasColumnName("collected_at");

        builder.HasIndex(x => x.CollectedAt);
    }
}
