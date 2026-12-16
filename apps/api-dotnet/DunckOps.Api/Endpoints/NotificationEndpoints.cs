using System;
using DunckOps.Application.Commands.Notifications;
using DunckOps.Application.Queries.Notifications;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DunckOps.Api.Endpoints;

public class NotificationEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/notification-settings").WithTags("NotificationSettings").RequireAuthorization();

        group.MapGet("", async (IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new GetNotificationSettingsQuery(companyId, userId);
            var result = await mediator.Send(query);

            return Results.Ok(result);
        });

        group.MapPut("", async (UpdateNotificationSettingsRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new UpdateNotificationSettingsCommand(
                companyId,
                userId,
                request.TelegramEnabled,
                request.TelegramBotToken,
                request.TelegramChatId,
                request.SlackEnabled,
                request.SlackWebhookUrl,
                request.TeamsEnabled,
                request.TeamsWebhookUrl,
                request.DiscordEnabled,
                request.DiscordWebhookUrl,
                request.Email,
                request.Webhook,
                request.Mattermost
            );

            var result = await mediator.Send(command);

            return Results.Ok(new { success = result });
        });

        group.MapPost("/test/{channel}", async (string channel, UpdateNotificationSettingsRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new TestNotificationSettingsCommand(
                companyId,
                userId,
                channel,
                request.TelegramEnabled,
                request.TelegramBotToken,
                request.TelegramChatId,
                request.SlackEnabled,
                request.SlackWebhookUrl,
                request.TeamsEnabled,
                request.TeamsWebhookUrl,
                request.DiscordEnabled,
                request.DiscordWebhookUrl,
                request.Email,
                request.Webhook,
                request.Mattermost
            );

            var result = await mediator.Send(command);

            return Results.Ok(new { success = result });
        });

        group.MapGet("/logs", async (
            int? page, 
            int? pageSize, 
            string? channel, 
            string? status, 
            IMediator mediator, 
            HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new GetNotificationLogsQuery(
                companyId,
                userId,
                page ?? 1,
                pageSize ?? 10,
                channel,
                status
            );

            var result = await mediator.Send(query);

            return Results.Ok(result);
        });
    }
}

public record UpdateNotificationSettingsRequest(
    bool TelegramEnabled,
    string? TelegramBotToken,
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
