using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.ControlPlane;

public record GetProjectByIdQuery(Guid CompanyId, Guid UserId, Guid ProjectId) : IRequest<ProjectDto?>;

public class GetProjectByIdQueryHandler : IRequestHandler<GetProjectByIdQuery, ProjectDto?>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;

    public GetProjectByIdQueryHandler(IApplicationDbContext context, IAuthorizationService authorizationService)
    {
        _context = context;
        _authorizationService = authorizationService;
    }

    public async Task<ProjectDto?> Handle(GetProjectByIdQuery request, CancellationToken cancellationToken)
    {
        var accessibleDatabaseIds = await _authorizationService.GetAccessibleDatabaseIdsForPermissionAsync(request.CompanyId, request.UserId, "view", cancellationToken);

        if (accessibleDatabaseIds != null && accessibleDatabaseIds.Count == 0)
        {
            return null;
        }

        var project = await _context.Projects
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == request.ProjectId && p.CompanyId == request.CompanyId, cancellationToken);

        if (project == null) return null;

        var databasesQuery = _context.DatabaseInstances.AsNoTracking().Where(d => d.CompanyId == request.CompanyId && d.ProjectId == request.ProjectId && !d.IsTemporary);
        
        if (accessibleDatabaseIds != null)
        {
            databasesQuery = databasesQuery.Where(d => accessibleDatabaseIds.Contains(d.Id));
        }

        var databases = await databasesQuery.ToListAsync(cancellationToken);

        if (accessibleDatabaseIds != null && databases.Count == 0)
        {
            return null;
        }

        var dbCount = databases.Count;
        if (_context is IServerAgentDbContext agents &&
            await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
            dbCount += await agents.RemotePostgresProvisions.AsNoTracking().CountAsync(x => x.CompanyId == request.CompanyId &&
                x.ProjectId == request.ProjectId && x.IsActive && x.CataloguedAtUtc != null, cancellationToken);
        var scCount = databases.Where(d => d.StorageConfigId.HasValue).Select(d => d.StorageConfigId).Distinct().Count();

        return new ProjectDto(
            project.Id,
            project.Name,
            project.Slug,
            project.Description,
            project.Environment.ToString().ToLower(),
            project.Status.ToString().ToLower(),
            project.CreatedAt,
            project.UpdatedAt,
            new ProjectCountDto(dbCount, scCount)
        );
    }
}
