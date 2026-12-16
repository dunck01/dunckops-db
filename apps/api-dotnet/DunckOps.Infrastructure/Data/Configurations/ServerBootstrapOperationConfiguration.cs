using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public sealed class ServerBootstrapOperationConfiguration : IEntityTypeConfiguration<ServerBootstrapOperation>
{
    public void Configure(EntityTypeBuilder<ServerBootstrapOperation> builder)
    {
        builder.ToTable("server_bootstrap_operations", table => table.HasCheckConstraint(
            "ck_server_bootstrap_state", "state IN ('Reserved', 'Executing', 'Verifying', 'OutcomeUnknown', 'ReconciliationRequired', 'Completed')"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.CompanyId).HasColumnName("company_id");
        builder.Property(x => x.ServerId).HasColumnName("server_id");
        builder.Property(x => x.RequestedByUserId).HasColumnName("requested_by_user_id");
        builder.Property(x => x.ServiceKeySecretId).HasColumnName("service_key_secret_id");
        builder.Property(x => x.Host).HasColumnName("host").HasMaxLength(255).IsRequired();
        builder.Property(x => x.SshPort).HasColumnName("ssh_port");
        builder.Property(x => x.ExpectedFingerprint).HasColumnName("expected_fingerprint").HasMaxLength(64).IsRequired();
        builder.Property(x => x.State).HasColumnName("state").HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.AttemptId).HasColumnName("attempt_id");
        builder.Property(x => x.GuardedAttemptId).HasColumnName("guarded_attempt_id");
        builder.Property(x => x.AttemptStartedAtUtc).HasColumnName("attempt_started_at_utc");
        builder.Property(x => x.CompletedAtUtc).HasColumnName("completed_at_utc");
        builder.Property(x => x.Revision).HasColumnName("revision").IsConcurrencyToken();
        builder.Property(x => x.IsActive).HasColumnName("is_active");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        builder.HasIndex(x => new { x.CompanyId, x.ServerId }).IsUnique().HasFilter("state <> 'Completed'");
        builder.HasOne<Server>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ServerId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Secret>().WithMany().HasForeignKey(x => x.ServiceKeySecretId).OnDelete(DeleteBehavior.Restrict);
    }
}
