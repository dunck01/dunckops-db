using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public sealed class ServerAgentBindingConfiguration : IEntityTypeConfiguration<ServerAgentBinding>
{
    public void Configure(EntityTypeBuilder<ServerAgentBinding> builder)
    {
        builder.ToTable("server_agent_bindings", table =>
        {
            table.HasCheckConstraint("ck_server_agent_binding_state", "state IN ('pending', 'active', 'reconciliation_required', 'revoked')");
            table.HasCheckConstraint("ck_server_agent_binding_ids", "agent_instance_id <> '00000000-0000-0000-0000-000000000000' AND revision >= 0");
            table.HasCheckConstraint("ck_server_agent_transport", "(verified_transport_host IS NULL AND verified_transport_port IS NULL AND transport_revision = 0) OR (verified_transport_host IS NOT NULL AND verified_transport_port IS NOT NULL AND verified_transport_port BETWEEN 1 AND 65535 AND transport_revision > 0)");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.CompanyId).HasColumnName("company_id");
        builder.Property(x => x.ServerId).HasColumnName("server_id");
        builder.Property(x => x.AgentInstanceId).HasColumnName("agent_instance_id");
        builder.Property(x => x.CredentialId).HasColumnName("credential_id");
        builder.Property(x => x.State).HasColumnName("state").HasMaxLength(32).IsRequired();
        builder.Property(x => x.Revision).HasColumnName("revision").IsConcurrencyToken();
        builder.Property(x => x.VerifiedTransportHost).HasColumnName("verified_transport_host").HasMaxLength(255);
        builder.Property(x => x.VerifiedTransportPort).HasColumnName("verified_transport_port");
        builder.Property(x => x.TransportRevision).HasColumnName("transport_revision").IsConcurrencyToken();
        builder.Property(x => x.SuspensionOperationId).HasColumnName("suspension_operation_id");
        builder.Property(x => x.IsActive).HasColumnName("is_active");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        builder.HasIndex(x => new { x.CompanyId, x.ServerId }).IsUnique().HasFilter("state <> 'revoked'");
        builder.HasIndex(x => x.AgentInstanceId).IsUnique().HasFilter("state <> 'revoked'");
        builder.HasIndex(x => x.CredentialId).IsUnique().HasFilter("state <> 'revoked'");
        builder.HasOne<Server>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ServerId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ServerAgentCredential>().WithMany().HasForeignKey(x => new { x.CompanyId, x.CredentialId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}
