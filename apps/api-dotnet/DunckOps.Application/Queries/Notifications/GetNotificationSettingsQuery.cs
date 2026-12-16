using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Application.Queries.Notifications;

public record NotificationSettingsDto(
    Guid CompanyId,
    bool TelegramEnabled,
    string? TelegramBotToken, // "********" se configurado
    string? TelegramChatId,
    bool SlackEnabled,
    string? SlackWebhookUrl,
    bool TeamsEnabled,
    string? TeamsWebhookUrl,
    bool DiscordEnabled,
    string? DiscordWebhookUrl,
    DunckOps.Application.Commands.Notifications.EmailChannelSettings? Email = null,
    DunckOps.Application.Commands.Notifications.WebhookChannelSettings? Webhook = null,
    DunckOps.Application.Commands.Notifications.MattermostChannelSettings? Mattermost = null
);

public record GetNotificationSettingsQuery(Guid CompanyId, Guid UserId) : IRequest<NotificationSettingsDto>;

public class GetNotificationSettingsQueryHandler : IRequestHandler<GetNotificationSettingsQuery, NotificationSettingsDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;

    public GetNotificationSettingsQueryHandler(IApplicationDbContext context, IAuthorizationService authorizationService)
    {
        _context = context;
        _authorizationService = authorizationService;
    }

    public async Task<NotificationSettingsDto> Handle(GetNotificationSettingsQuery request, CancellationToken cancellationToken)
    {
        // Verificar autorização
        var hasAccess = await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken);
        if (!hasAccess)
        {
            throw new UnauthorizedAccessException(LocalizedText.Select("Você não tem permissão para visualizar as configurações de notificação desta empresa.", "You do not have permission to view this company's notification settings."));
        }

        // Buscar as configurações no banco
        var settings = await _context.NotificationSettings
            .FirstOrDefaultAsync(s => s.CompanyId == request.CompanyId, cancellationToken);

        if (settings == null)
        {
            // Retorna configurações padrão caso não existam no banco ainda
            return new NotificationSettingsDto(
                request.CompanyId,
                false,
                null,
                null,
                false,
                null,
                false,
                null,
                false,
                null
            );
        }

        // Mascarar campos confidenciais
        var telegramBotToken = string.IsNullOrEmpty(settings.TelegramBotToken) ? null : "********";
        var discordWebhookUrl = string.IsNullOrEmpty(settings.DiscordWebhookUrl) ? null : "********";
        return new NotificationSettingsDto(
            settings.CompanyId,
            settings.TelegramEnabled,
            telegramBotToken,
            settings.TelegramChatId,
            settings.SlackEnabled,
            settings.SlackWebhookUrl,
            settings.TeamsEnabled,
            settings.TeamsWebhookUrl,
            settings.DiscordEnabled,
            discordWebhookUrl,
            DunckOps.Application.Commands.Notifications.NotificationChannelSecrets.MaskedEmail(settings),
            DunckOps.Application.Commands.Notifications.NotificationChannelSecrets.MaskedWebhook(settings),
            new DunckOps.Application.Commands.Notifications.MattermostChannelSettings(settings.MattermostEnabled, string.IsNullOrEmpty(settings.MattermostUrl) ? null : "********")
        );
    }
}
