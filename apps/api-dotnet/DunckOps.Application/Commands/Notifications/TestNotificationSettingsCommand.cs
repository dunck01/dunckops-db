using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Application.Commands.Notifications;

public record TestNotificationSettingsCommand(
    Guid CompanyId,
    Guid UserId,
    string Channel,
    bool TelegramEnabled,
    string? TelegramBotToken,
    string? TelegramChatId,
    bool SlackEnabled,
    string? SlackWebhookUrl,
    bool TeamsEnabled,
    string? TeamsWebhookUrl,
    bool DiscordEnabled,
    string? DiscordWebhookUrl,
    EmailChannelSettings? Email = null,
    WebhookChannelSettings? Webhook = null,
    MattermostChannelSettings? Mattermost = null
) : IRequest<bool>;

public class TestNotificationSettingsCommandHandler : IRequestHandler<TestNotificationSettingsCommand, bool>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IEncryptionService _encryptionService;
    private readonly IAlertNotificationService _alertNotificationService;

    public TestNotificationSettingsCommandHandler(
        IApplicationDbContext context,
        IAuthorizationService authorizationService,
        IEncryptionService encryptionService,
        IAlertNotificationService alertNotificationService)
    {
        _context = context;
        _authorizationService = authorizationService;
        _encryptionService = encryptionService;
        _alertNotificationService = alertNotificationService;
    }

    public async Task<bool> Handle(TestNotificationSettingsCommand request, CancellationToken cancellationToken)
    {
        static string? NormalizeOptional(string? value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        var hasAccess = await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken);
        if (!hasAccess)
        {
            throw new UnauthorizedAccessException(LocalizedText.Select("Você não tem privilégios de Admin para testar as configurações de notificação.", "You do not have Admin privileges to test the notification settings."));
        }

        var settings = await _context.NotificationSettings
            .FirstOrDefaultAsync(s => s.CompanyId == request.CompanyId, cancellationToken);

        var tempSettings = new NotificationSettings
        {
            CompanyId = request.CompanyId,
            TelegramEnabled = request.TelegramEnabled,
            TelegramChatId = NormalizeOptional(request.TelegramChatId),
            SlackEnabled = request.SlackEnabled,
            SlackWebhookUrl = NormalizeOptional(request.SlackWebhookUrl),
            TeamsEnabled = request.TeamsEnabled,
            TeamsWebhookUrl = NormalizeOptional(request.TeamsWebhookUrl),
            DiscordEnabled = request.DiscordEnabled
        };

        var telegramBotToken = NormalizeOptional(request.TelegramBotToken);
        if (telegramBotToken == "********")
        {
            tempSettings.TelegramBotToken = settings?.TelegramBotToken;
        }
        else if (!string.IsNullOrEmpty(telegramBotToken))
        {
            tempSettings.TelegramBotToken = _encryptionService.Encrypt(telegramBotToken);
        }

        var discordWebhookUrl = NormalizeOptional(request.DiscordWebhookUrl);
        if (discordWebhookUrl == "********")
        {
            tempSettings.DiscordWebhookUrl = settings?.DiscordWebhookUrl;
        }
        else if (!string.IsNullOrEmpty(discordWebhookUrl))
        {
            tempSettings.DiscordWebhookUrl = _encryptionService.Encrypt(discordWebhookUrl);
        }

        NotificationChannelSecrets.Apply(tempSettings, settings, request.Email, request.Webhook, _encryptionService, request.Mattermost);
        return await _alertNotificationService.TestNotificationChannelAsync(request.Channel, tempSettings, cancellationToken);
    }
}
