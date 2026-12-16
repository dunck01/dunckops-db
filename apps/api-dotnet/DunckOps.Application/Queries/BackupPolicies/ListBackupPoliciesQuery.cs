using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.BackupPolicies;

public record ListBackupPoliciesQuery(Guid CompanyId, Guid UserId) : IRequest<List<BackupPolicyDto>>;

public record BackupPolicyDto(
    Guid Id,
    Guid CompanyId,
    Guid? ProjectId,
    Guid? DatabaseInstanceId,
    string Schedule,
    string RetentionMode,
    int RetentionValue,
    bool PitrEnabled,
    int WalIntervalSeconds,
    bool AutoHealOnValidationFailure,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    int? GfsDaily = null,
    int? GfsWeekly = null,
    int? GfsMonthly = null,
    int? GfsHourly = null,
    int? GfsYearly = null,
    int? MaxBackupMiB = null
);

public class ListBackupPoliciesQueryHandler : IRequestHandler<ListBackupPoliciesQuery, List<BackupPolicyDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;

    public ListBackupPoliciesQueryHandler(IApplicationDbContext context, IAuthorizationService authorizationService)
    {
        _context = context;
        _authorizationService = authorizationService;
    }

    public async Task<List<BackupPolicyDto>> Handle(ListBackupPoliciesQuery request, CancellationToken cancellationToken)
    {
        var accessibleDatabaseIds = await _authorizationService.GetAccessibleDatabaseIdsForPermissionAsync(request.CompanyId, request.UserId, "view_backups", cancellationToken);
        if (accessibleDatabaseIds != null && accessibleDatabaseIds.Count == 0)
        {
            return new List<BackupPolicyDto>();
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

        var policies = await query
            .OrderByDescending(p => p.CreatedAt)
            .ToListAsync(cancellationToken);

        return policies.Select(p => new BackupPolicyDto(
            p.Id,
            p.CompanyId,
            p.ProjectId,
            p.DatabaseInstanceId,
            p.Schedule,
            p.RetentionMode.ToString().ToLower(),
            p.RetentionValue,
            p.PitrEnabled,
            p.WalIntervalSeconds,
            p.AutoHealOnValidationFailure,
            p.CreatedAt,
            p.UpdatedAt,
            p.GfsDaily,
            p.GfsWeekly,
            p.GfsMonthly,
            p.GfsHourly,
            p.GfsYearly,
            p.MaxBackupMiB
        )).ToList();
    }
}
