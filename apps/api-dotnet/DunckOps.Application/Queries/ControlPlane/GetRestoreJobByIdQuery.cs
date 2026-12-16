using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Security;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.ControlPlane;

public record GetRestoreJobByIdQuery(Guid CompanyId, Guid UserId, Guid JobId) : IRequest<RestoreJobDto?>;

public record RestoreJobDto(
    Guid Id, 
    Guid SourceDatabaseId, 
    Guid? TargetDatabaseId,
    string RestorePoint, 
    string Status, 
    string? RequestedBy,
    string? ErrorMessage,
    DateTime CreatedAt, 
    DateTime? StartedAt,
    DateTime? CompletedAt,
    DatabaseSummaryDto SourceDatabase,
    DatabaseSummaryDto? TargetDatabase
);

public class GetRestoreJobByIdQueryHandler : IRequestHandler<GetRestoreJobByIdQuery, RestoreJobDto?>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;

    public GetRestoreJobByIdQueryHandler(IApplicationDbContext context, IAuthorizationService authorizationService)
    {
        _context = context;
        _authorizationService = authorizationService;
    }

    public async Task<RestoreJobDto?> Handle(GetRestoreJobByIdQuery request, CancellationToken cancellationToken)
    {
        var job = await _context.RestoreJobs
            .AsNoTracking()
            .FirstOrDefaultAsync(j => j.Id == request.JobId && j.CompanyId == request.CompanyId, cancellationToken);

        if (job == null) return null;

        var sourceDatabase = await _authorizationService.AssertDatabasePermissionAsync(
            request.CompanyId,
            request.UserId,
            job.SourceDatabaseId,
            PermissionNames.PitrView,
            cancellationToken);
        if (sourceDatabase == null) return null;

        DatabaseSummaryDto? targetSummary = null;
        if (job.TargetDatabaseId.HasValue)
        {
            var accessibleTargetIds = await _authorizationService.GetAccessibleDatabaseIdsForPermissionAsync(
                request.CompanyId,
                request.UserId,
                PermissionNames.DatabaseView,
                cancellationToken);
            var targetId = job.TargetDatabaseId.Value;
            if (accessibleTargetIds == null || accessibleTargetIds.Contains(targetId))
            {
                targetSummary = await _context.DatabaseInstances
                    .AsNoTracking()
                    .Where(d => d.Id == targetId && d.CompanyId == request.CompanyId)
                    .Select(d => new DatabaseSummaryDto(d.Id, d.DatabaseName ?? "TargetDB"))
                    .FirstOrDefaultAsync(cancellationToken);
            }
        }

        return new RestoreJobDto(
            job.Id, 
            job.SourceDatabaseId, 
            targetSummary?.Id,
            job.RestorePoint.ToString("o"), 
            job.Status.ToString().ToLower(), 
            job.RequestedBy,
            string.IsNullOrWhiteSpace(job.ErrorMessage) ? null : FriendlyErrorParser.Parse(job.ErrorMessage, "restore"),
            job.CreatedAt, 
            job.StartedAt,
            job.CompletedAt,
            new DatabaseSummaryDto(sourceDatabase.Id, sourceDatabase.DatabaseName ?? "SourceDB"),
            targetSummary
        );
    }
}
