using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("users");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.Name).HasColumnName("name");
        builder.Property(x => x.Email).HasColumnName("email");
        builder.Property(x => x.PasswordHash).HasColumnName("password_hash");
        builder.Property(x => x.Status).HasColumnName("status");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        builder.Property(x => x.SystemRole).HasColumnName("system_role");

        // Security Fields
        builder.Property(x => x.IsMfaEnabled).HasColumnName("is_mfa_enabled").HasDefaultValue(false);
        builder.Property(x => x.MfaSecret).HasColumnName("mfa_secret").IsRequired(false);
        builder.Property(x => x.FailedLoginAttempts).HasColumnName("failed_login_attempts").HasDefaultValue(0);
        builder.Property(x => x.LockedOutUntil).HasColumnName("locked_out_until").IsRequired(false);
        builder.Property(x => x.SessionsValidAfter).HasColumnName("sessions_valid_after").HasDefaultValueSql("NOW()");
    }
}
