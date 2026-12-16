using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.Alerts;

public record AcknowledgeAlertCommand(Guid CompanyId, Guid UserId, Guid AlertId) : IRequest<bool>;

public class AcknowledgeAlertCommandHandler : IRequestHandler<AcknowledgeAlertCommand, bool>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;

    public AcknowledgeAlertCommandHandler(IApplicationDbContext context, IAuthorizationService authorizationService)
    {
        _context = context;
        _authorizationService = authorizationService;
    }

    public async Task<bool> Handle(AcknowledgeAlertCommand request, CancellationToken cancellationToken)
    {
        var alert = await _context.Alerts
            .FirstOrDefaultAsync(a => a.Id == request.AlertId && a.CompanyId == request.CompanyId, cancellationToken);

        if (alert == null) return false;

        var canManageCompany = await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken);
        if (!canManageCompany)
        {
            var accessibleDatabaseIds = await _authorizationService.GetAccessibleDatabaseIdsForPermissionAsync(request.CompanyId, request.UserId, "alerts.acknowledge", cancellationToken);
            if (accessibleDatabaseIds == null)
            {
                canManageCompany = true;
            }
            else if (alert.ResourceType == "database")
            {
                canManageCompany = accessibleDatabaseIds.Contains(alert.ResourceId);
            }
            else if (alert.ResourceType == "backup")
            {
                canManageCompany = await _context.Backups
                    .AsNoTracking()
                    .AnyAsync(b => b.Id == alert.ResourceId && b.CompanyId == request.CompanyId && accessibleDatabaseIds.Contains(b.DatabaseInstanceId), cancellationToken);
            }
            else if (alert.ResourceType == "restore")
            {
                canManageCompany = await _context.RestoreJobs
                    .AsNoTracking()
                    .AnyAsync(r => r.Id == alert.ResourceId && r.CompanyId == request.CompanyId && accessibleDatabaseIds.Contains(r.SourceDatabaseId), cancellationToken);
            }
        }

        if (!canManageCompany) return false;

        alert.AcknowledgedAt = DateTime.UtcNow;
        alert.MarkAsUpdated();

        await _context.SaveChangesAsync(cancellationToken);

        return true;
    }
}
