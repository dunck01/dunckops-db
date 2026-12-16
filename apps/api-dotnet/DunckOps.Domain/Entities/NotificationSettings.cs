using System;

namespace DunckOps.Domain.Entities;

public class NotificationSettings : Entity
{
    public Guid CompanyId { get; set; }
    
    // Telegram Settings
    public bool TelegramEnabled { get; set; }
    public string? TelegramBotToken { get; set; } // Encriptado
    public string? TelegramChatId { get; set; }

    // Slack Settings
    public bool SlackEnabled { get; set; }
    public string? SlackWebhookUrl { get; set; }

    // Microsoft Teams Settings
    public bool TeamsEnabled { get; set; }
    public string? TeamsWebhookUrl { get; set; }

    // Discord Settings
    public bool DiscordEnabled { get; set; }
    public string? DiscordWebhookUrl { get; set; } // Encriptado

    // E-mail (SMTP)
    public bool EmailEnabled { get; set; }
    public string? SmtpHost { get; set; }
    public int? SmtpPort { get; set; }
    public string? SmtpUsername { get; set; }
    public string? SmtpPassword { get; set; } // Encriptado
    public string? SmtpFrom { get; set; }
    public string? SmtpTo { get; set; } // Comma-separated recipients
    public bool SmtpUseTls { get; set; } = true;

    // Generic webhook (JSON POST, optional HMAC-SHA256 signature)
    public bool WebhookEnabled { get; set; }
    public bool MattermostEnabled { get; set; }
    public string? WebhookUrl { get; set; } // Encriptado
    public string? MattermostUrl { get; set; } // Encriptado
    public string? WebhookSecret { get; set; } // Encriptado

    // Relations
    public Company Company { get; set; }
}
