using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.Notifications;

public record GetNotificationLogsQuery(
    Guid CompanyId,
    Guid UserId,
    int Page = 1,
    int PageSize = 10,
    string? Channel = null,
    string? Status = null
) : IRequest<GetNotificationLogsResultDto>;

public record GetNotificationLogsResultDto(
    List<NotificationLogDto> Items,
    int TotalCount,
    int Page,
    int PageSize
);

public record NotificationLogDto(
    Guid Id,
    Guid? AlertId,
    string? AlertMessage,
    string? AlertType,
    string Channel,
    string Recipient,
    string Status,
    string? ErrorMessage,
    DateTime SentAt
);

public class GetNotificationLogsQueryHandler : IRequestHandler<GetNotificationLogsQuery, GetNotificationLogsResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;

    public GetNotificationLogsQueryHandler(IApplicationDbContext context, IAuthorizationService authorizationService)
    {
        _context = context;
        _authorizationService = authorizationService;
    }

    public async Task<GetNotificationLogsResultDto> Handle(GetNotificationLogsQuery request, CancellationToken cancellationToken)
    {
        var hasAccess = await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken);
        if (!hasAccess)
        {
            throw new ForbiddenException(LocalizedText.Select("Você não tem permissão para visualizar estes logs.", "You do not have permission to view these logs."));
        }

        var query = _context.NotificationLogs
            .AsNoTracking()
            .Include(n => n.Alert)
            .Where(n => n.CompanyId == request.CompanyId);

        if (!string.IsNullOrWhiteSpace(request.Channel))
        {
            query = query.Where(n => n.Channel == request.Channel.ToLower());
        }

        if (!string.IsNullOrWhiteSpace(request.Status))
        {
            query = query.Where(n => n.Status == request.Status.ToLower());
        }

        var totalCount = await query.CountAsync(cancellationToken);

        var sendFailure = LocalizedText.Select(
            "Não foi possível enviar a notificação. Consulte os logs do serviço.",
            "The notification could not be sent. Check the service logs.");
        var items = await query
            .OrderByDescending(n => n.SentAt)
            .Skip((request.Page - 1) * request.PageSize)
            .Take(request.PageSize)
            .Select(n => new NotificationLogDto(
                n.Id,
                n.AlertId,
                n.Alert != null ? n.Alert.Message : null,
                n.Alert != null ? n.Alert.Type.ToString() : null,
                n.Channel,
                n.Recipient,
                n.Status,
                n.Status == "failed" ? sendFailure : null,
                n.SentAt
            ))
            .ToListAsync(cancellationToken);

        return new GetNotificationLogsResultDto(items, totalCount, request.Page, request.PageSize);
    }
}
