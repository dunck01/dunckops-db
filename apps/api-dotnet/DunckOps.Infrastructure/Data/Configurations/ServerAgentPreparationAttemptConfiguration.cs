using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public sealed class ServerAgentPreparationAttemptConfiguration : IEntityTypeConfiguration<ServerAgentPreparationAttempt>
{
    public void Configure(EntityTypeBuilder<ServerAgentPreparationAttempt> builder)
    {
        builder.ToTable("server_agent_preparation_attempts", table =>
        {
            table.HasCheckConstraint("ck_server_agent_preparation_state", "state IN ('reserved', 'dispatching', 'runtime_installing', 'ledger_ready', 'credential_dispatching', 'credential_staged', 'agent_launching', 'agent_launched', 'verified', 'reconciliation_required')");
            table.HasCheckConstraint("ck_server_agent_preparation_revision", "revision >= 0 AND ssh_port BETWEEN 1 AND 65535");
            table.HasCheckConstraint("ck_server_agent_preparation_dispatch", "(state = 'reserved' AND dispatch_started_at_utc IS NULL) OR (state <> 'reserved' AND dispatch_started_at_utc IS NOT NULL)");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.CompanyId).HasColumnName("company_id");
        builder.Property(x => x.ServerId).HasColumnName("server_id");
        builder.Property(x => x.BindingId).HasColumnName("binding_id");
        builder.Property(x => x.RequestedByUserId).HasColumnName("requested_by_user_id");
        builder.Property(x => x.SshKeySecretId).HasColumnName("ssh_key_secret_id");
        builder.Property(x => x.Host).HasColumnName("host").HasMaxLength(255).IsRequired();
        builder.Property(x => x.SshPort).HasColumnName("ssh_port");
        builder.Property(x => x.SshUser).HasColumnName("ssh_user").HasMaxLength(128).IsRequired();
        builder.Property(x => x.ExpectedFingerprint).HasColumnName("expected_fingerprint").HasMaxLength(64).IsRequired();
        builder.Property(x => x.State).HasColumnName("state").HasMaxLength(32).IsRequired();
        builder.Property(x => x.Revision).HasColumnName("revision").IsConcurrencyToken();
        builder.Property(x => x.DispatchStartedAtUtc).HasColumnName("dispatch_started_at_utc");
        builder.Property(x => x.LaunchExecutionId).HasColumnName("launch_execution_id");
        builder.Property(x => x.IsActive).HasColumnName("is_active");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        // Only one attempt per binding until a durable fencing/recovery protocol exists.
        builder.HasIndex(x => x.BindingId).IsUnique();
        builder.HasOne<ServerAgentBinding>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ServerId, x.BindingId })
            .HasPrincipalKey(x => new { x.CompanyId, x.ServerId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(x => x.RequestedByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Secret>().WithMany().HasForeignKey(x => x.SshKeySecretId).OnDelete(DeleteBehavior.Restrict);
    }
}
