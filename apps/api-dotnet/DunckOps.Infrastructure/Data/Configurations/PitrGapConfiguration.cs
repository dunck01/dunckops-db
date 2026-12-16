using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public class PitrGapConfiguration : IEntityTypeConfiguration<PitrGap>
{
    public void Configure(EntityTypeBuilder<PitrGap> builder)
    {
        builder.ToTable("pitr_gaps");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.CompanyId).HasColumnName("company_id");
        builder.Property(x => x.DatabaseInstanceId).HasColumnName("database_instance_id");

        builder.Property(x => x.StartAt).HasColumnName("start_at");
        builder.Property(x => x.EndAt).HasColumnName("end_at");
        builder.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(500);

        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");

        // Relations
        builder.HasOne(x => x.Company)
            .WithMany(x => x.PitrGaps)
            .HasForeignKey(x => x.CompanyId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.DatabaseInstance)
            .WithMany(x => x.PitrGaps)
            .HasForeignKey(x => x.DatabaseInstanceId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
