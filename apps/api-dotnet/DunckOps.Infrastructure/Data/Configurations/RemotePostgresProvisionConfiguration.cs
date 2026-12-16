using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public sealed class RemotePostgresProvisionConfiguration : IEntityTypeConfiguration<RemotePostgresProvision>
{
    public void Configure(EntityTypeBuilder<RemotePostgresProvision> b)
    {
        b.ToTable("remote_postgres_provisions", t =>
        {
            t.HasCheckConstraint("ck_remote_pg_state", "\"State\" IN ('reserved','dispatching','ready','reconciliation_required')");
            t.HasCheckConstraint("ck_remote_pg_dispatch", "(\"State\" = 'reserved' AND \"DispatchedAtUtc\" IS NULL) OR (\"State\" <> 'reserved' AND \"DispatchedAtUtc\" IS NOT NULL)");
            t.HasCheckConstraint("ck_remote_pg_ready", "\"State\" <> 'ready' OR (\"ContainerId\" IS NOT NULL AND \"Port\" BETWEEN 1 AND 65535)");
            t.HasCheckConstraint("ck_remote_pg_catalog", "(\"CataloguedAtUtc\" IS NULL AND \"CataloguedByUserId\" IS NULL) OR (\"CataloguedAtUtc\" IS NOT NULL AND \"CataloguedByUserId\" IS NOT NULL AND \"ContainerId\" IS NOT NULL AND \"Port\" IS NOT NULL AND \"Port\" BETWEEN 1 AND 65535 AND \"DispatchedAtUtc\" IS NOT NULL)");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Revision).IsConcurrencyToken();
        b.Property(x => x.Name).HasMaxLength(63).IsRequired();
        b.Property(x => x.Image).HasMaxLength(512).IsRequired();
        b.Property(x => x.Major).HasMaxLength(2).IsRequired();
        b.Property(x => x.State).HasMaxLength(32).IsRequired();
        b.Property(x => x.EncryptedPassword).IsRequired();
        b.Property(x => x.ContainerId).HasMaxLength(64);
        // Permanent reservation even after an uncertain outcome. No name-based retry.
        b.HasIndex(x => new { x.CompanyId, x.ServerId, x.Name }).IsUnique();
        b.HasIndex(x => new { x.CompanyId, x.ProjectId, x.CataloguedAtUtc });
        b.HasOne<ServerAgentBinding>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ServerId, x.BindingId })
            .HasPrincipalKey(x => new { x.CompanyId, x.ServerId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.RequestedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}
