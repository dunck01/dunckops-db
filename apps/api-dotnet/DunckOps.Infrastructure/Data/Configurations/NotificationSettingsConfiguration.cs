using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DunckOps.Infrastructure.Data.Configurations;

public class NotificationSettingsConfiguration : IEntityTypeConfiguration<NotificationSettings>
{
    public void Configure(EntityTypeBuilder<NotificationSettings> builder)
    {
        builder.ToTable("notification_settings");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.CompanyId).HasColumnName("company_id");

        builder.Property(x => x.TelegramEnabled).HasColumnName("telegram_enabled");
        builder.Property(x => x.TelegramBotToken).HasColumnName("telegram_bot_token");
        builder.Property(x => x.TelegramChatId).HasColumnName("telegram_chat_id");

        builder.Property(x => x.SlackEnabled).HasColumnName("slack_enabled");
        builder.Property(x => x.SlackWebhookUrl).HasColumnName("slack_webhook_url");

        builder.Property(x => x.TeamsEnabled).HasColumnName("teams_enabled");
        builder.Property(x => x.TeamsWebhookUrl).HasColumnName("teams_webhook_url");

        builder.Property(x => x.DiscordEnabled).HasColumnName("discord_enabled");
        builder.Property(x => x.DiscordWebhookUrl).HasColumnName("discord_webhook_url");
        builder.Property(x => x.EmailEnabled).HasColumnName("email_enabled");
        builder.Property(x => x.SmtpHost).HasColumnName("smtp_host").HasMaxLength(255);
        builder.Property(x => x.SmtpPort).HasColumnName("smtp_port");
        builder.Property(x => x.SmtpUsername).HasColumnName("smtp_username").HasMaxLength(255);
        builder.Property(x => x.SmtpPassword).HasColumnName("smtp_password");
        builder.Property(x => x.SmtpFrom).HasColumnName("smtp_from").HasMaxLength(255);
        builder.Property(x => x.SmtpTo).HasColumnName("smtp_to").HasMaxLength(1000);
        builder.Property(x => x.SmtpUseTls).HasColumnName("smtp_use_tls").HasDefaultValue(true);
        builder.Property(x => x.WebhookEnabled).HasColumnName("webhook_enabled");
        builder.Property(x => x.MattermostEnabled).HasColumnName("mattermost_enabled");
        builder.Property(x => x.WebhookUrl).HasColumnName("webhook_url");
        builder.Property(x => x.MattermostUrl).HasColumnName("mattermost_url");
        builder.Property(x => x.WebhookSecret).HasColumnName("webhook_secret");

        builder.Property(x => x.CreatedAt).HasColumnName("created_at");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at");

        // Relação 1:1 com Company
        builder.HasOne(x => x.Company)
            .WithOne(x => x.NotificationSettings)
            .HasForeignKey<NotificationSettings>(x => x.CompanyId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
