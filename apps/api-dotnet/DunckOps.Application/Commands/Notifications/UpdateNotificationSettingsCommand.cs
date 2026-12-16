using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Application.Commands.Notifications;

public record UpdateNotificationSettingsCommand(
    Guid CompanyId,
    Guid UserId,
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

public class UpdateNotificationSettingsCommandHandler : IRequestHandler<UpdateNotificationSettingsCommand, bool>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IEncryptionService _encryptionService;

    public UpdateNotificationSettingsCommandHandler(
        IApplicationDbContext context,
        IAuthorizationService authorizationService,
        IEncryptionService encryptionService)
    {
        _context = context;
        _authorizationService = authorizationService;
        _encryptionService = encryptionService;
    }

    public async Task<bool> Handle(UpdateNotificationSettingsCommand request, CancellationToken cancellationToken)
    {
        static string? NormalizeOptional(string? value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        // 1. Verificar se o usuário tem privilégio Admin na empresa
        var hasAccess = await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken);
        if (!hasAccess)
        {
            throw new UnauthorizedAccessException(LocalizedText.Select("Você não tem privilégios de Admin para alterar as configurações de notificação.", "You do not have Admin privileges to change the notification settings."));
        }

        // 2. Buscar as configurações existentes
        var settings = await _context.NotificationSettings
            .FirstOrDefaultAsync(s => s.CompanyId == request.CompanyId, cancellationToken);

        var isNew = false;
        if (settings == null)
        {
            isNew = true;
            settings = new NotificationSettings
            {
                Id = Guid.NewGuid(),
                CompanyId = request.CompanyId
            };
        }

        // 3. Atualizar as flags gerais
        settings.TelegramEnabled = request.TelegramEnabled;
        settings.TelegramChatId = NormalizeOptional(request.TelegramChatId);
        settings.SlackEnabled = request.SlackEnabled;
        settings.SlackWebhookUrl = NormalizeOptional(request.SlackWebhookUrl);
        settings.TeamsEnabled = request.TeamsEnabled;
        settings.TeamsWebhookUrl = NormalizeOptional(request.TeamsWebhookUrl);
        settings.DiscordEnabled = request.DiscordEnabled;
        settings.MarkAsUpdated();

        // 4. Tratar campos confidenciais
        var telegramBotToken = NormalizeOptional(request.TelegramBotToken);
        if (!string.IsNullOrEmpty(telegramBotToken) && telegramBotToken != "********")
        {
            settings.TelegramBotToken = _encryptionService.Encrypt(telegramBotToken);
        }
        else if (string.IsNullOrEmpty(telegramBotToken))
        {
            settings.TelegramBotToken = null;
        }

        var discordWebhookUrl = NormalizeOptional(request.DiscordWebhookUrl);
        if (!string.IsNullOrEmpty(discordWebhookUrl) && discordWebhookUrl != "********")
        {
            settings.DiscordWebhookUrl = _encryptionService.Encrypt(discordWebhookUrl);
        }
        else if (string.IsNullOrEmpty(discordWebhookUrl))
        {
            settings.DiscordWebhookUrl = null;
        }

        NotificationChannelSecrets.Apply(settings, settings, request.Email, request.Webhook, _encryptionService, request.Mattermost);

        // 5. Salvar
        if (isNew)
        {
            _context.NotificationSettings.Add(settings);
        }

        await _context.SaveChangesAsync(cancellationToken);
        return true;
    }
}
