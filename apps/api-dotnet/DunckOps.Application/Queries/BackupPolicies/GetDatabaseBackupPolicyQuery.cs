using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.BackupPolicies;

public record GetDatabaseBackupPolicyQuery(Guid CompanyId, Guid UserId, Guid DatabaseInstanceId) : IRequest<BackupPolicyDto?>;

public class GetDatabaseBackupPolicyQueryHandler : IRequestHandler<GetDatabaseBackupPolicyQuery, BackupPolicyDto?>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;

    public GetDatabaseBackupPolicyQueryHandler(IApplicationDbContext context, IAuthorizationService authorizationService)
    {
        _context = context;
        _authorizationService = authorizationService;
    }

    public async Task<BackupPolicyDto?> Handle(GetDatabaseBackupPolicyQuery request, CancellationToken cancellationToken)
    {
        var database = await _authorizationService.AssertDatabasePermissionAsync(request.CompanyId, request.UserId, request.DatabaseInstanceId, "view_backups", cancellationToken);
        if (database == null) return null;

        var policy = await _context.BackupPolicys
            .AsNoTracking()
            .Where(p => p.CompanyId == request.CompanyId && p.DatabaseInstanceId == request.DatabaseInstanceId)
            .OrderByDescending(p => p.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (policy == null) return null;

        return new BackupPolicyDto(
            policy.Id,
            policy.CompanyId,
            policy.ProjectId,
            policy.DatabaseInstanceId,
            policy.Schedule,
            policy.RetentionMode.ToString().ToLower(),
            policy.RetentionValue,
            policy.PitrEnabled,
            policy.WalIntervalSeconds,
            policy.AutoHealOnValidationFailure,
            policy.CreatedAt,
            policy.UpdatedAt,
            policy.GfsDaily,
            policy.GfsWeekly,
            policy.GfsMonthly,
            policy.GfsHourly,
            policy.GfsYearly,
            policy.MaxBackupMiB
        );
    }
}
