using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public sealed class ServerAccessRecoveryReceiptConfiguration : IEntityTypeConfiguration<ServerAccessRecoveryReceipt>
{
    public void Configure(EntityTypeBuilder<ServerAccessRecoveryReceipt> b)
    {
        b.ToTable("server_access_recovery_receipts"); b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id"); b.Property(x => x.CompanyId).HasColumnName("company_id");
        b.Property(x => x.ServerId).HasColumnName("server_id"); b.Property(x => x.RequestedByUserId).HasColumnName("requested_by_user_id");
        b.Property(x => x.PackageSha256).HasColumnName("package_sha256").HasMaxLength(64);
        b.Property(x => x.State).HasColumnName("state").HasMaxLength(32);
        b.Property(x => x.Revision).HasColumnName("revision").IsConcurrencyToken();
        b.Property(x => x.GuardedRevision).HasColumnName("guarded_revision");
        b.Property(x => x.PreviousOwnerUserId).HasColumnName("previous_owner_user_id");
        b.Property(x => x.IsActive).HasColumnName("is_active"); b.Property(x => x.CreatedAt).HasColumnName("created_at"); b.Property(x => x.UpdatedAt).HasColumnName("updated_at");
    }
}
