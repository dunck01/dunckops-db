using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public class ServerConfiguration : IEntityTypeConfiguration<Server>
{
    public void Configure(EntityTypeBuilder<Server> builder)
    {
        builder.ToTable("servers");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.CompanyId).HasColumnName("company_id");
        builder.Property(x => x.Name).HasColumnName("name");
        builder.Property(x => x.Host).HasColumnName("host");
        builder.Property(x => x.SshPort).HasColumnName("ssh_port");
        builder.Property(x => x.SshUser).HasColumnName("ssh_user");
        builder.Property(x => x.SshKeySecretId).HasColumnName("ssh_key_secret_id");
        builder.Property(x => x.SshPasswordSecretId).HasColumnName("ssh_password_secret_id");
        builder.Property(x => x.Status).HasColumnName("status");
        builder.Property(x => x.LastSeenAt).HasColumnName("last_seen_at");
        builder.Property(x => x.Metadata).HasColumnName("metadata");
        builder.Property(x => x.WalgVersion).HasColumnName("walg_version");
        builder.Property(x => x.PreparedAt).HasColumnName("prepared_at");
        builder.Property(x => x.PgDataPath).HasColumnName("pg_data_path");
        builder.Property(x => x.PreparationStatus).HasColumnName("preparation_status");
        builder.Property(x => x.ArchivedAt).HasColumnName("archived_at");
        // Archived servers are hidden everywhere; their agent history stays referenced by FK (RESTRICT).
        builder.HasQueryFilter(x => x.ArchivedAt == null);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");
    }
}
