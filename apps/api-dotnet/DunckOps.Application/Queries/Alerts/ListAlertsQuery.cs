using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.Alerts;

public record ListAlertsQuery(
    Guid CompanyId,
    Guid UserId,
    string? Status,
    string? Type,
    string? Severity
) : IRequest<AlertsListDto>;

public record AlertsListDto(List<AlertDto> Alerts, int PendingCount);

public record AlertDto(
    Guid Id,
    string Type,
    string Severity,
    string Message,
    string ResourceType,
    Guid ResourceId,
    DateTime? AcknowledgedAt,
    DateTime? ResolvedAt,
    string? ResolutionReason,
    DateTime CreatedAt
);

public class ListAlertsQueryHandler : IRequestHandler<ListAlertsQuery, AlertsListDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;

    public ListAlertsQueryHandler(IApplicationDbContext context, IAuthorizationService authorizationService)
    {
        _context = context;
        _authorizationService = authorizationService;
    }

    public async Task<AlertsListDto> Handle(ListAlertsQuery request, CancellationToken cancellationToken)
    {
        var visibleAlerts = _context.Alerts.AsNoTracking()
            .Where(a => a.CompanyId == request.CompanyId &&
                (a.ResolvedAt != null || a.ResourceType != "database" ||
                    _context.DatabaseInstances.Any(d => d.Id == a.ResourceId && d.CompanyId == request.CompanyId && d.IsActive)));
        var query = visibleAlerts;

        var accessibleDatabaseIds = await _authorizationService.GetAccessibleDatabaseIdsForPermissionAsync(request.CompanyId, request.UserId, "view", cancellationToken);
        if (accessibleDatabaseIds != null && accessibleDatabaseIds.Count == 0)
        {
            return new AlertsListDto(new List<AlertDto>(), 0);
        }

        List<Guid>? accessibleBackupIds = null;
        List<Guid>? accessibleRestoreIds = null;

        if (accessibleDatabaseIds != null)
        {
            accessibleBackupIds = await _context.Backups
                .AsNoTracking()
                .Where(b => b.CompanyId == request.CompanyId && accessibleDatabaseIds.Contains(b.DatabaseInstanceId))
                .Select(b => b.Id)
                .ToListAsync(cancellationToken);

            accessibleRestoreIds = await _context.RestoreJobs
                .AsNoTracking()
                .Where(r => r.CompanyId == request.CompanyId && accessibleDatabaseIds.Contains(r.SourceDatabaseId))
                .Select(r => r.Id)
                .ToListAsync(cancellationToken);

            query = query.Where(a =>
                (a.ResourceType == "database" && accessibleDatabaseIds.Contains(a.ResourceId)) ||
                (a.ResourceType == "backup" && accessibleBackupIds.Contains(a.ResourceId)) ||
                (a.ResourceType == "restore" && accessibleRestoreIds.Contains(a.ResourceId)));
        }

        if (!string.IsNullOrEmpty(request.Status))
        {
            if (request.Status == "pending")
                query = query.Where(a => a.ResolvedAt == null && a.AcknowledgedAt == null);
            else if (request.Status == "acknowledged")
                query = query.Where(a => a.ResolvedAt == null && a.AcknowledgedAt != null);
            else if (request.Status == "resolved")
                query = query.Where(a => a.ResolvedAt != null);
        }

        if (!string.IsNullOrEmpty(request.Type))
        {
            var normalizedType = request.Type.Replace("_", "");
            if (Enum.TryParse<Domain.Enums.AlertType>(normalizedType, true, out var alertType))
                query = query.Where(a => a.Type == alertType);
        }

        if (!string.IsNullOrEmpty(request.Severity))
        {
            if (Enum.TryParse<Domain.Enums.AlertSeverity>(request.Severity, true, out var alertSeverity))
                query = query.Where(a => a.Severity == alertSeverity);
        }

        var alerts = await query
            .OrderByDescending(a => a.CreatedAt)
            .ToListAsync(cancellationToken);

        var pendingQuery = visibleAlerts.Where(a => a.ResolvedAt == null && a.AcknowledgedAt == null);

        if (accessibleDatabaseIds != null)
        {
            pendingQuery = pendingQuery.Where(a =>
                (a.ResourceType == "database" && accessibleDatabaseIds.Contains(a.ResourceId)) ||
                (a.ResourceType == "backup" && accessibleBackupIds != null && accessibleBackupIds.Contains(a.ResourceId)) ||
                (a.ResourceType == "restore" && accessibleRestoreIds != null && accessibleRestoreIds.Contains(a.ResourceId)));
        }

        var pendingCount = await pendingQuery.CountAsync(cancellationToken);

        var alertDtos = alerts.Select(a => new AlertDto(
            a.Id,
            a.Type.ToString().ToLower(),
            a.Severity.ToString().ToLower(),
            a.MessageEn is null ? a.Message : DunckOps.Application.Common.Helpers.LocalizedText.Select(a.Message, a.MessageEn),
            a.ResourceType,
            a.ResourceId,
            a.AcknowledgedAt,
            a.ResolvedAt,
            a.ResolutionReason,
            a.CreatedAt
        )).ToList();

        return new AlertsListDto(alertDtos, pendingCount);
    }
}
