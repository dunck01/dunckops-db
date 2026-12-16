using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public class DockerAuditLogConfiguration : IEntityTypeConfiguration<DockerAuditLog>
{
    public void Configure(EntityTypeBuilder<DockerAuditLog> builder)
    {
        builder.ToTable("docker_audit_logs");
        builder.HasKey(x => x.Id);

        builder.HasOne(x => x.Server)
            .WithMany()
            .HasForeignKey(x => x.ServerId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasOne(x => x.PerformedByUser)
            .WithMany()
            .HasForeignKey(x => x.PerformedByUserId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
