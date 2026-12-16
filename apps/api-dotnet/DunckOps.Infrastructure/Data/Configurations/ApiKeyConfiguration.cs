using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public class ApiKeyConfiguration : IEntityTypeConfiguration<ApiKey>
{
    public void Configure(EntityTypeBuilder<ApiKey> builder)
    {
        builder.ToTable("api_keys");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.CompanyId).HasColumnName("company_id");
        builder.Property(x => x.Name).HasColumnName("name");
        builder.Property(x => x.Prefix).HasColumnName("prefix");
        builder.Property(x => x.KeyHash).HasColumnName("key_hash");
        builder.Property(x => x.Role).HasColumnName("role");
        builder.Property(x => x.Permissions).HasColumnName("permissions");
        builder.Property(x => x.Status).HasColumnName("status");
        builder.Property(x => x.LastUsedAt).HasColumnName("last_used_at");
        builder.Property(x => x.ExpiresAt).HasColumnName("expires_at");
        builder.Property(x => x.RevokedAt).HasColumnName("revoked_at");
        builder.Property(x => x.CreatedByUserId).HasColumnName("created_by_user_id");
        builder.HasIndex(x => x.Prefix).IsUnique();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");
    }
}
