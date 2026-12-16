using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public sealed class ServerAgentWorkflowConfiguration : IEntityTypeConfiguration<ServerAgentWorkflow>
{
    public void Configure(EntityTypeBuilder<ServerAgentWorkflow> b)
    {
        b.ToTable("server_agent_workflows", t => {
            t.HasCheckConstraint("ck_server_agent_workflow_state", "state IN ('planned','running','uncertain','completed','paused','cancelled')");
            t.HasCheckConstraint("ck_server_agent_workflow_slot", "holds_slot = (state IN ('planned','running','uncertain'))");
            t.HasCheckConstraint("ck_server_agent_workflow_kind", "kind IN ('configure','suspend','resume','revoke','rotate_ssh','rotate_agent','update','rollback','uninstall')");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id");
        b.Property(x => x.CompanyId).HasColumnName("company_id");
        b.Property(x => x.ServerId).HasColumnName("server_id");
        b.Property(x => x.RequestedByUserId).HasColumnName("requested_by_user_id");
        b.Property(x => x.Kind).HasColumnName("kind").HasMaxLength(32);
        b.Property(x => x.PlanJson).HasColumnName("plan_json").HasMaxLength(16384);
        b.Property(x => x.PlanHash).HasColumnName("plan_hash").HasMaxLength(64);
        b.Property(x => x.State).HasColumnName("state").HasMaxLength(32);
        b.Property(x => x.Step).HasColumnName("step").HasMaxLength(64);
        b.Property(x => x.Code).HasColumnName("code").HasMaxLength(64);
        b.Property(x => x.Revision).HasColumnName("revision").IsConcurrencyToken();
        b.Property(x => x.ExpiresAtUtc).HasColumnName("expires_at_utc");
        b.Property(x => x.HoldsSlot).HasColumnName("holds_slot");
        b.Property(x => x.MaintenanceGateRequired).HasColumnName("maintenance_gate_required");
        b.Property(x => x.CandidateEncryptedValue).HasColumnName("candidate_encrypted_value");
        b.Property(x => x.PreviousEncryptedValue).HasColumnName("previous_encrypted_value");
        b.Property(x => x.IsActive).HasColumnName("is_active");
        b.Property(x => x.CreatedAt).HasColumnName("created_at");
        b.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        b.HasIndex(x => new { x.CompanyId, x.ServerId }).IsUnique().HasFilter("holds_slot");
        b.HasOne<Server>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ServerId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class ServerConnectionObservationConfiguration : IEntityTypeConfiguration<ServerConnectionObservation>
{
    public void Configure(EntityTypeBuilder<ServerConnectionObservation> b)
    {
        b.ToTable("server_connection_observations");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id");
        b.Property(x => x.CompanyId).HasColumnName("company_id");
        b.Property(x => x.ServerId).HasColumnName("server_id");
        b.Property(x => x.SnapshotHash).HasColumnName("snapshot_hash").HasMaxLength(64);
        b.Property(x => x.Code).HasColumnName("code").HasMaxLength(64);
        b.Property(x => x.Layer).HasColumnName("layer").HasMaxLength(32);
        b.Property(x => x.ValidUntilUtc).HasColumnName("valid_until_utc");
        b.Property(x => x.CreatedAt).HasColumnName("created_at");
        b.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        b.Property(x => x.IsActive).HasColumnName("is_active");
        b.HasIndex(x => new { x.CompanyId, x.ServerId, x.CreatedAt });
        b.HasOne<Server>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ServerId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}
