using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public class AlertConfiguration : IEntityTypeConfiguration<Alert>
{
    public void Configure(EntityTypeBuilder<Alert> builder)
    {
        builder.ToTable("alerts");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.CompanyId).HasColumnName("company_id");
        builder.Property(x => x.Type).HasColumnName("type");
        builder.Property(x => x.Severity).HasColumnName("severity");
        builder.Property(x => x.Message).HasColumnName("message");
        builder.Property(x => x.MessageEn).HasColumnName("message_en");
        builder.Property(x => x.ResourceType).HasColumnName("resource_type");
        builder.Property(x => x.ResourceId).HasColumnName("resource_id");
        builder.Property(x => x.AcknowledgedAt).HasColumnName("acknowledged_at");
        builder.Property(x => x.ResolvedAt).HasColumnName("resolved_at");
        builder.Property(x => x.ResolutionReason).HasColumnName("resolution_reason").HasMaxLength(500);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
    }
}
