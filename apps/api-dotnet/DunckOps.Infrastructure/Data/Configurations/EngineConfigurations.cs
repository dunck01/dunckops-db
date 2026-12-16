using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public sealed class EngineHostConfiguration : IEntityTypeConfiguration<EngineHost>
{
    public void Configure(EntityTypeBuilder<EngineHost> b)
    {
        b.ToTable("engine_hosts", t =>
        {
            t.HasCheckConstraint("ck_engine_host_agent_binding", "\"ServerAgentBindingId\" IS NULL OR \"ServerId\" IS NOT NULL");
        });
        b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new { x.CompanyId, x.Id });
        b.Property(x => x.AgentId).HasMaxLength(256).IsRequired();
        b.Property(x => x.Name).HasMaxLength(256).IsRequired();
        b.HasIndex(x => new { x.CompanyId, x.AgentId }).IsUnique();
        b.HasIndex(x => new { x.CompanyId, x.ServerAgentBindingId }).IsUnique().HasFilter("\"ServerAgentBindingId\" IS NOT NULL");
        b.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Server>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ServerId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ServerAgentBinding>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ServerId, x.ServerAgentBindingId })
            .HasPrincipalKey(x => new { x.CompanyId, x.ServerId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class EngineSourceConfiguration : IEntityTypeConfiguration<EngineSource>
{
    public void Configure(EntityTypeBuilder<EngineSource> b)
    {
        b.ToTable("engine_sources", t =>
        {
            t.HasCheckConstraint("ck_engine_source_scope", "\"Scope\" IN ('instance','database')");
            t.HasCheckConstraint("ck_engine_source_state", "\"State\" IN ('active','reserved','reconciliation_required','released','deleting')");
            t.HasCheckConstraint("ck_engine_source_container", "\"State\" <> 'active' OR \"ContainerId\" ~ '^[a-f0-9]{64}$'");
            t.HasCheckConstraint("ck_engine_source_origin", "NOT \"IsRestoreTarget\" OR \"OriginSourceId\" IS NOT NULL");
            t.HasCheckConstraint("ck_engine_source_identity", "\"Engine\" IN ('mysql','mariadb','mongodb','cassandra') AND \"Scope\" = 'instance' AND \"DatabaseName\" = ''");
        });
        b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new { x.CompanyId, x.Id });
        b.HasAlternateKey(x => new { x.CompanyId, x.ProjectId, x.Id });
        b.Property(x => x.Engine).HasMaxLength(32).IsRequired();
        b.Property(x => x.ContainerId).HasMaxLength(256).IsRequired();
        b.Property(x => x.DatabaseName).HasMaxLength(128).IsRequired();
        b.Property(x => x.Name).HasMaxLength(256).IsRequired();
        b.Property(x => x.Scope).HasMaxLength(32).IsRequired();
        b.Property(x => x.State).HasMaxLength(32).IsRequired();
        b.HasOne<EngineOperationExecution>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ReservationOwnerExecutionId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<DatabaseInstance>().WithMany().HasForeignKey(x => new { x.CompanyId, x.DatabaseInstanceId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.CompanyId, x.HostId, x.Engine, x.ContainerId, x.DatabaseName }).IsUnique();
        b.HasOne<Project>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ProjectId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<EngineHost>().WithMany().HasForeignKey(x => new { x.CompanyId, x.HostId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<StorageConfig>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ProjectId, x.StorageConfigId })
            .HasPrincipalKey(x => new { x.CompanyId, x.ProjectId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Secret>().WithMany().HasForeignKey(x => x.CredentialSecretId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<EngineSource>().WithMany().HasForeignKey(x => new { x.CompanyId, x.OriginSourceId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class EngineOperationExecutionConfiguration : IEntityTypeConfiguration<EngineOperationExecution>
{
    public void Configure(EntityTypeBuilder<EngineOperationExecution> b)
    {
        b.ToTable("engine_operation_executions", t =>
        {
            t.HasCheckConstraint("ck_engine_execution_agent_binding",
                "(\"ServerId\" IS NULL AND \"ServerAgentBindingId\" IS NULL AND \"AgentInstanceId\" IS NULL AND \"BindingRevision\" IS NULL) OR (\"ServerId\" IS NOT NULL AND \"ServerAgentBindingId\" IS NOT NULL AND \"AgentInstanceId\" IS NOT NULL AND \"BindingRevision\" IS NOT NULL AND \"BindingRevision\" >= 1)");
        });
        b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new { x.CompanyId, x.Id });
        b.HasIndex(x => new { x.CompanyId, x.OperationId }).IsUnique();
        b.HasIndex(x => x.JobExecutionId).IsUnique();
        b.HasIndex(x => new { x.State, x.CreatedAt });
        b.HasIndex(x => new { x.State, x.ClaimExpiresAtUtc });
        b.Property(x => x.PublishRemote).HasDefaultValue(false);
        b.Property(x => x.Engine).HasMaxLength(32).IsRequired();
        b.Property(x => x.Operation).HasMaxLength(64).IsRequired();
        b.Property(x => x.State).HasMaxLength(64).IsRequired();
        b.Property(x => x.ErrorCode).HasMaxLength(128);
        b.Property(x => x.HangfireId).HasMaxLength(128);
        b.HasOne<EngineSource>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ProjectId, x.SourceId })
            .HasPrincipalKey(x => new { x.CompanyId, x.ProjectId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<JobExecution>().WithMany().HasForeignKey(x => new { x.CompanyId, x.JobExecutionId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<EngineSource>().WithMany().HasForeignKey(x => new { x.CompanyId, x.TargetReservationSourceId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<StorageConfig>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ProjectId, x.StorageConfigId })
            .HasPrincipalKey(x => new { x.CompanyId, x.ProjectId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ServerAgentBinding>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ServerId, x.ServerAgentBindingId })
            .HasPrincipalKey(x => new { x.CompanyId, x.ServerId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class EngineSnapshotConfiguration : IEntityTypeConfiguration<EngineSnapshot>
{
    public void Configure(EntityTypeBuilder<EngineSnapshot> b)
    {
        b.ToTable("engine_snapshots", t => t.HasCheckConstraint("ck_engine_snapshot_size", "\"SizeBytes\" >= 0"));
        b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new { x.CompanyId, x.Id });
        b.HasIndex(x => new { x.CompanyId, x.Engine, x.SnapshotId }).IsUnique();
        b.Property(x => x.Engine).HasMaxLength(32).IsRequired();
        b.Property(x => x.Format).HasMaxLength(64).IsRequired();
        b.Property(x => x.State).HasMaxLength(64).IsRequired();
        b.Property(x => x.ManifestSha256).HasMaxLength(64).IsRequired();
        b.Property(x => x.NativeRelativePath).HasMaxLength(1024).IsRequired();
        b.HasOne<EngineSource>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ProjectId, x.SourceId })
            .HasPrincipalKey(x => new { x.CompanyId, x.ProjectId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class EngineSnapshotReplicaConfiguration : IEntityTypeConfiguration<EngineSnapshotReplica>
{
    public void Configure(EntityTypeBuilder<EngineSnapshotReplica> b)
    {
        b.ToTable("engine_snapshot_replicas", t => t.HasCheckConstraint("ck_engine_replica_bytes", "\"PlaintextBytes\" >= 0 AND \"CiphertextBytes\" >= 0"));
        b.HasKey(x => x.Id);
        b.HasIndex(x => new { x.CompanyId, x.SnapshotCatalogId, x.StorageConfigId }).IsUnique();
        b.HasIndex(x => new { x.StorageConfigId, x.ObjectKey }).IsUnique();
        b.Property(x => x.ObjectKey).HasMaxLength(1024).IsRequired();
        b.Property(x => x.ObjectVersionId).HasMaxLength(1024);
        b.Property(x => x.State).HasMaxLength(64).IsRequired();
        b.Property(x => x.CiphertextSha256).HasMaxLength(64);
        b.Property(x => x.PlaintextSha256).HasMaxLength(64);
        b.HasOne<EngineSnapshot>().WithMany().HasForeignKey(x => new { x.CompanyId, x.SnapshotCatalogId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<StorageConfig>().WithMany().HasForeignKey(x => new { x.CompanyId, x.StorageConfigId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class EngineArtifactLeaseConfiguration : IEntityTypeConfiguration<EngineArtifactLease>
{
    public void Configure(EntityTypeBuilder<EngineArtifactLease> b)
    {
        b.ToTable("engine_artifact_leases");
        b.HasKey(x => x.Id);
        b.Property(x => x.Kind).HasMaxLength(64).IsRequired();
        b.HasIndex(x => new { x.CompanyId, x.SnapshotCatalogId, x.ReleasedAtUtc });
        b.HasIndex(x => new { x.CompanyId, x.SnapshotCatalogId, x.ExecutionId, x.Kind }).IsUnique()
            .HasFilter("\"ReleasedAtUtc\" IS NULL AND \"ExecutionId\" IS NOT NULL");
        b.HasIndex(x => new { x.CompanyId, x.SnapshotCatalogId, x.ActorId, x.Kind }).IsUnique()
            .HasFilter("\"ReleasedAtUtc\" IS NULL AND \"ActorId\" IS NOT NULL");
        b.HasOne<EngineSnapshot>().WithMany().HasForeignKey(x => new { x.CompanyId, x.SnapshotCatalogId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<EngineOperationExecution>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ExecutionId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<EngineActor>().WithMany().HasForeignKey(x => new { x.CompanyId, x.ActorId })
            .HasPrincipalKey(x => new { x.CompanyId, x.ActorId }).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class EngineActorConfiguration : IEntityTypeConfiguration<EngineActor>
{
    public void Configure(EntityTypeBuilder<EngineActor> b)
    {
        b.ToTable("engine_actors");
        b.HasKey(x => x.Id);
        b.HasAlternateKey(x => new { x.CompanyId, x.ActorId });
        b.Property(x => x.Engine).HasMaxLength(32).IsRequired();
        b.Property(x => x.Kind).HasMaxLength(64).IsRequired();
        b.Property(x => x.State).HasMaxLength(64).IsRequired();
        b.Property(x => x.ContainerId).HasMaxLength(256);
        b.HasOne<EngineSource>().WithMany().HasForeignKey(x => new { x.CompanyId, x.SourceId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}
