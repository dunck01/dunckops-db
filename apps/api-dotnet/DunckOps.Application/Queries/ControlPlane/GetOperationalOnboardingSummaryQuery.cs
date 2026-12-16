using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.ControlPlane;

public record GetOperationalOnboardingSummaryQuery(Guid CompanyId, Guid UserId) : IRequest<OperationalOnboardingSummaryDto>;

public record OperationalOnboardingSummaryDto(
    bool HasProjects,
    bool HasStorage,
    bool HasDatabases,
    bool HasPolicies,
    bool HasCompletedBackup,
    bool HasValidationRestore,
    int ProjectCount,
    int StorageCount,
    int DatabaseCount,
    int PolicyCount
);

public class GetOperationalOnboardingSummaryQueryHandler : IRequestHandler<GetOperationalOnboardingSummaryQuery, OperationalOnboardingSummaryDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;

    public GetOperationalOnboardingSummaryQueryHandler(IApplicationDbContext context, IAuthorizationService authorizationService)
    {
        _context = context;
        _authorizationService = authorizationService;
    }

    public async Task<OperationalOnboardingSummaryDto> Handle(GetOperationalOnboardingSummaryQuery request, CancellationToken cancellationToken)
    {
        var accessibleDatabaseIds = await _authorizationService.GetAccessibleDatabaseIdsForPermissionAsync(request.CompanyId, request.UserId, "view", cancellationToken);
        var accessibleProjectIds = await _authorizationService.GetAccessibleProjectIdsForPermissionAsync(request.CompanyId, request.UserId, "view", cancellationToken);

        if (accessibleDatabaseIds != null && accessibleDatabaseIds.Count == 0)
        {
            return new OperationalOnboardingSummaryDto(false, false, false, false, false, false, 0, 0, 0, 0);
        }

        var projectsQuery = _context.Projects.AsNoTracking().Where(p => p.CompanyId == request.CompanyId);
        var databasesQuery = _context.DatabaseInstances.AsNoTracking().Where(d => d.CompanyId == request.CompanyId);

        if (accessibleDatabaseIds != null)
        {
            projectsQuery = projectsQuery.Where(p => accessibleProjectIds != null && accessibleProjectIds.Contains(p.Id));
            databasesQuery = databasesQuery.Where(d => accessibleDatabaseIds.Contains(d.Id));
        }

        var projectCount = await projectsQuery.CountAsync(cancellationToken);
        var databaseCount = await databasesQuery.CountAsync(cancellationToken);

        var storageQuery = _context.StorageConfigs.AsNoTracking().Where(s => s.CompanyId == request.CompanyId);
        if (accessibleDatabaseIds != null)
        {
            var accessibleStorageIds = await databasesQuery
                .Where(d => d.StorageConfigId.HasValue)
                .Select(d => d.StorageConfigId!.Value)
                .Distinct()
                .ToListAsync(cancellationToken);

            storageQuery = storageQuery.Where(s => accessibleStorageIds.Contains(s.Id));
        }

        var policyQuery = _context.BackupPolicys.AsNoTracking().Where(p => p.CompanyId == request.CompanyId);
        if (accessibleDatabaseIds != null)
        {
            policyQuery = policyQuery.Where(p =>
                (p.DatabaseInstanceId.HasValue && accessibleDatabaseIds.Contains(p.DatabaseInstanceId.Value)) ||
                (p.ProjectId.HasValue && accessibleProjectIds != null && accessibleProjectIds.Contains(p.ProjectId.Value)));
        }

        var storageCount = await storageQuery.CountAsync(cancellationToken);
        var policyCount = await policyQuery.CountAsync(cancellationToken);

        var hasCompletedBackup = await _context.Backups
            .AsNoTracking()
            .Where(b => b.CompanyId == request.CompanyId &&
                b.Status == JobStatus.Completed &&
                b.Type == BackupType.Full &&
                b.ManifestSha256 != null &&
                b.ArtifactCount > 0 &&
                b.IntegrityError == null)
            .Where(b => accessibleDatabaseIds == null || accessibleDatabaseIds.Contains(b.DatabaseInstanceId))
            .AnyAsync(cancellationToken);

        var hasValidationRestore = await _context.RestoreJobs
            .AsNoTracking()
            .Where(r => r.CompanyId == request.CompanyId && r.Status == JobStatus.Completed && r.IsValidation)
            .Where(r => accessibleDatabaseIds == null || accessibleDatabaseIds.Contains(r.SourceDatabaseId))
            .AnyAsync(cancellationToken);

        return new OperationalOnboardingSummaryDto(
            projectCount > 0,
            storageCount > 0,
            databaseCount > 0,
            policyCount > 0,
            hasCompletedBackup,
            hasValidationRestore,
            projectCount,
            storageCount,
            databaseCount,
            policyCount
        );
    }
}
