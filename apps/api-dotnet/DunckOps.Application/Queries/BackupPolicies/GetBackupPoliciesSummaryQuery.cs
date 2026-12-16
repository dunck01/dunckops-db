using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.BackupPolicies;

public record GetBackupPoliciesSummaryQuery(Guid CompanyId, Guid UserId) : IRequest<BackupPoliciesSummaryDto>;

public record BackupPoliciesSummaryDto(bool HasPolicies, int PolicyCount);

public class GetBackupPoliciesSummaryQueryHandler : IRequestHandler<GetBackupPoliciesSummaryQuery, BackupPoliciesSummaryDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;

    public GetBackupPoliciesSummaryQueryHandler(IApplicationDbContext context, IAuthorizationService authorizationService)
    {
        _context = context;
        _authorizationService = authorizationService;
    }

    public async Task<BackupPoliciesSummaryDto> Handle(GetBackupPoliciesSummaryQuery request, CancellationToken cancellationToken)
    {
        var accessibleDatabaseIds = await _authorizationService.GetAccessibleDatabaseIdsForPermissionAsync(request.CompanyId, request.UserId, "view_backups", cancellationToken);
        if (accessibleDatabaseIds != null && accessibleDatabaseIds.Count == 0)
        {
            return new BackupPoliciesSummaryDto(false, 0);
        }

        var query = _context.BackupPolicys
            .AsNoTracking()
            .Where(p => p.CompanyId == request.CompanyId);

        if (accessibleDatabaseIds != null)
        {
            var accessibleProjectIds = await _authorizationService.GetAccessibleProjectIdsForPermissionAsync(request.CompanyId, request.UserId, "view_backups", cancellationToken);
            query = query.Where(p =>
                (p.DatabaseInstanceId.HasValue && accessibleDatabaseIds.Contains(p.DatabaseInstanceId.Value)) ||
                (p.ProjectId.HasValue && accessibleProjectIds != null && accessibleProjectIds.Contains(p.ProjectId.Value)));
        }

        var count = await query
            .CountAsync(cancellationToken);

        return new BackupPoliciesSummaryDto(count > 0, count);
    }
}
