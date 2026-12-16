using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public class DatabaseAccessConfiguration : IEntityTypeConfiguration<DatabaseAccess>
{
    public void Configure(EntityTypeBuilder<DatabaseAccess> builder)
    {
        builder.ToTable("database_access");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.CompanyId).HasColumnName("company_id");
        builder.Property(x => x.UserId).HasColumnName("user_id");
        builder.Property(x => x.DatabaseInstanceId).HasColumnName("database_instance_id");
        builder.Property(x => x.Permissions).HasColumnName("permissions");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");
    }
}
