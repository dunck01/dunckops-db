using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public class AuditLogConfiguration : IEntityTypeConfiguration<AuditLog>
{
    public void Configure(EntityTypeBuilder<AuditLog> builder)
    {
        builder.ToTable("audit_logs");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.CompanyId).HasColumnName("company_id");
        builder.Property(x => x.ProjectId).HasColumnName("project_id");
        builder.Property(x => x.UserId).HasColumnName("user_id");
        builder.Property(x => x.ApiKeyId).HasColumnName("api_key_id");
        builder.Property(x => x.Action).HasColumnName("action");
        builder.Property(x => x.EntityType).HasColumnName("entity_type");
        builder.Property(x => x.EntityId).HasColumnName("entity_id");
        builder.Property(x => x.Metadata).HasColumnName("metadata");
        builder.Property(x => x.IpAddress).HasColumnName("ip_address");
        builder.Property(x => x.UserAgent).HasColumnName("user_agent");
        builder.Property(x => x.Hash).HasColumnName("hash");
        builder.Property(x => x.PreviousHash).HasColumnName("previous_hash");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
    }
}
