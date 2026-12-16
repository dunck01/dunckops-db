using FluentValidation;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;

namespace DunckOps.Application.Commands.Notifications;

// E-mail (SMTP) and generic webhook channels. Secrets travel masked ("********") once stored, like the other channels.
public sealed record EmailChannelSettings(bool Enabled, string? Host, int? Port, string? Username, string? Password,
    string? From, string? To, bool UseTls = true);

public sealed record MattermostChannelSettings(bool Enabled, string? Url);

public sealed record WebhookChannelSettings(bool Enabled, string? Url, string? Secret);

public static class NotificationChannelSecrets
{
    public const string Mask = "********";

    static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    // Masked value keeps the stored secret, empty clears it, anything else is encrypted.
    static string? Secret(string? requested, string? stored, IEncryptionService encryption)
    {
        var value = Optional(requested);
        return value == Mask ? stored : value is null ? null : encryption.Encrypt(value);
    }

    public static void Apply(NotificationSettings target, NotificationSettings? stored, EmailChannelSettings? email,
        WebhookChannelSettings? webhook, IEncryptionService encryption, MattermostChannelSettings? mattermost = null)
    {
        if (email is not null)
        {
            // The stored password only follows the same server and login; a new host or user must type it again.
            // Compared before assigning: on save, target and stored are the same entity.
            var sameServer = stored is not null && string.Equals(stored.SmtpHost, Optional(email.Host), StringComparison.OrdinalIgnoreCase) &&
                stored.SmtpUsername == Optional(email.Username);
            target.EmailEnabled = email.Enabled;
            target.SmtpHost = Optional(email.Host);
            target.SmtpPort = email.Port;
            target.SmtpUsername = Optional(email.Username);
            target.SmtpPassword = Secret(email.Password, sameServer ? stored!.SmtpPassword : null, encryption);
            target.SmtpFrom = Optional(email.From);
            target.SmtpTo = Optional(email.To);
            target.SmtpUseTls = email.UseTls;
        }
        if (mattermost is not null)
        {
            target.MattermostEnabled = mattermost.Enabled;
            target.MattermostUrl = Secret(mattermost.Url, stored?.MattermostUrl, encryption);
            if (mattermost.Enabled && target.MattermostUrl is null)
                throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Informe a URL do Mattermost.", "Enter the Mattermost URL."));
        }
        if (webhook is not null)
        {
            target.WebhookEnabled = webhook.Enabled;
            target.WebhookUrl = Secret(webhook.Url, stored?.WebhookUrl, encryption);
            target.WebhookSecret = Secret(webhook.Secret, stored?.WebhookSecret, encryption);
        }
    }

    public static EmailChannelSettings MaskedEmail(NotificationSettings s) => new(s.EmailEnabled, s.SmtpHost, s.SmtpPort, s.SmtpUsername,
        string.IsNullOrEmpty(s.SmtpPassword) ? null : Mask, s.SmtpFrom, s.SmtpTo, s.SmtpUseTls);

    public static WebhookChannelSettings MaskedWebhook(NotificationSettings s) => new(s.WebhookEnabled,
        string.IsNullOrEmpty(s.WebhookUrl) ? null : Mask, string.IsNullOrEmpty(s.WebhookSecret) ? null : Mask);
}

public sealed class EmailChannelSettingsValidator : FluentValidation.AbstractValidator<EmailChannelSettings>
{
    public EmailChannelSettingsValidator()
    {
        static string L(string pt, string en) => DunckOps.Application.Common.Helpers.LocalizedText.Select(pt, en);
        RuleFor(x => x.Host).NotEmpty().MaximumLength(255).WithMessage(_ => L("Informe o servidor SMTP.", "Enter the SMTP server.")).When(x => x.Enabled);
        RuleFor(x => x.Port).InclusiveBetween(1, 65535).WithMessage(_ => L("Porta SMTP inválida.", "Invalid SMTP port.")).When(x => x.Port.HasValue);
        RuleFor(x => x.From).NotEmpty().EmailAddress().MaximumLength(255).WithMessage(_ => L("Remetente de e-mail inválido.", "Invalid sender e-mail.")).When(x => x.Enabled);
        RuleFor(x => x.To).NotEmpty().MaximumLength(1000).Must(BeEmailList)
            .WithMessage(_ => L("Destinatários inválidos: use e-mails separados por vírgula.", "Invalid recipients: use comma-separated e-mails.")).When(x => x.Enabled);
        RuleFor(x => x.Username).MaximumLength(255);
        RuleFor(x => x.Password).MaximumLength(500);
    }

    private static bool BeEmailList(string? value) => value is not null && value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        is { Length: > 0 and <= 20 } list && list.All(e => System.Net.Mail.MailAddress.TryCreate(e, out _));
}

public sealed class WebhookChannelSettingsValidator : FluentValidation.AbstractValidator<WebhookChannelSettings>
{
    public WebhookChannelSettingsValidator()
    {
        static string L(string pt, string en) => DunckOps.Application.Common.Helpers.LocalizedText.Select(pt, en);
        RuleFor(x => x.Url).NotEmpty().MaximumLength(500).Must(BeHttpUrl)
            .WithMessage(_ => L("Informe uma URL de webhook HTTP ou HTTPS válida (endereços locais deste servidor não são aceitos).", "Enter a valid HTTP or HTTPS webhook URL (addresses local to this server are not accepted).")).When(x => x.Enabled || !string.IsNullOrWhiteSpace(x.Url));
        RuleFor(x => x.Secret).MaximumLength(200);
    }

    // Private networks stay allowed (self-hosted receivers), but not this host itself or link-local metadata endpoints.
    private static bool BeHttpUrl(string? value) => value == NotificationChannelSecrets.Mask ||
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) && uri.UserInfo.Length == 0 &&
        !uri.IsLoopback && !(System.Net.IPAddress.TryParse(uri.IdnHost, out var ip) &&
            (ip.IsIPv6LinkLocal || ip.Equals(System.Net.IPAddress.Any) || ip.Equals(System.Net.IPAddress.IPv6Any) ||
             ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && ip.GetAddressBytes() is [169, 254, ..]));
}
