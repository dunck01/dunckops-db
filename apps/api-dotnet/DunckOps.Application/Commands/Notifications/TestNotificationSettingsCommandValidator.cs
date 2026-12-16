using FluentValidation;

namespace DunckOps.Application.Commands.Notifications;

public class TestNotificationSettingsCommandValidator : AbstractValidator<TestNotificationSettingsCommand>
{
    public TestNotificationSettingsCommandValidator()
    {
        RuleFor(x => x.Channel)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Channel é obrigatório.", "Channel is required."))
            .Must(x => x == "telegram" || x == "slack" || x == "teams" || x == "discord" || x == "email" || x == "webhook" || x == "mattermost")
            .WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Channel deve ser 'telegram', 'slack', 'teams', 'discord', 'email' , 'webhook' ou 'mattermost'.", "Channel must be 'telegram', 'slack', 'teams', 'discord', 'email' , 'webhook' or 'mattermost'."));

        RuleFor(x => x.TelegramBotToken)
            .MaximumLength(200).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("TelegramBotToken deve ter no máximo 200 caracteres.", "TelegramBotToken must contain at most 200 characters."))
            .When(x => !string.IsNullOrWhiteSpace(x.TelegramBotToken));

        RuleFor(x => x.TelegramChatId)
            .MaximumLength(100).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("TelegramChatId deve ter no máximo 100 caracteres.", "TelegramChatId must contain at most 100 characters."))
            .When(x => !string.IsNullOrWhiteSpace(x.TelegramChatId));

        RuleFor(x => x.SlackWebhookUrl)
            .MaximumLength(500).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("SlackWebhookUrl deve ter no máximo 500 caracteres.", "SlackWebhookUrl must contain at most 500 characters."))
            .When(x => !string.IsNullOrWhiteSpace(x.SlackWebhookUrl));

        RuleFor(x => x.TeamsWebhookUrl)
            .MaximumLength(500).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("TeamsWebhookUrl deve ter no máximo 500 caracteres.", "TeamsWebhookUrl must contain at most 500 characters."))
            .When(x => !string.IsNullOrWhiteSpace(x.TeamsWebhookUrl));

        RuleFor(x => x.DiscordWebhookUrl)
            .MaximumLength(500).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("DiscordWebhookUrl deve ter no máximo 500 caracteres.", "DiscordWebhookUrl must contain at most 500 characters."))
            .Must(BeDiscordWebhookUrl).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("DiscordWebhookUrl deve ser uma URL HTTPS válida do webhook do Discord.", "DiscordWebhookUrl must be a valid HTTPS Discord webhook URL."))
            .When(x => !string.IsNullOrWhiteSpace(x.DiscordWebhookUrl));

        RuleFor(x => x.Email!).SetValidator(new EmailChannelSettingsValidator()).When(x => x.Email is not null);
        When(x => x.Mattermost != null, () => RuleFor(x => new WebhookChannelSettings(x.Mattermost!.Enabled, x.Mattermost.Url, null))
            .SetValidator(new WebhookChannelSettingsValidator()).OverridePropertyName("Mattermost"));
        RuleFor(x => x.Webhook!).SetValidator(new WebhookChannelSettingsValidator()).When(x => x.Webhook is not null);
    }

    private static bool BeDiscordWebhookUrl(string? value)
    {
        return value == "********" ||
            Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
            uri.Scheme == Uri.UriSchemeHttps &&
            uri.Host.Equals("discord.com", StringComparison.OrdinalIgnoreCase) &&
            uri.AbsolutePath.StartsWith("/api/webhooks/", StringComparison.Ordinal);
    }
}
