using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json.Serialization;
using DunckOps.Application.Common.Models;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.ControlPlane;

public record ListProjectsQuery(Guid CompanyId, Guid UserId, string? Search = null, int PageNumber = 1, int PageSize = 10) : IRequest<PagedResult<ProjectDto>>;

public record ProjectDto(
    Guid Id,
    string Name,
    string Slug,
    string? Description,
    string Environment,
    string Status,
    System.DateTime CreatedAt,
    System.DateTime? UpdatedAt,
    [property: JsonPropertyName("_count")] ProjectCountDto Count
);

public record ProjectCountDto(int Databases, int StorageConfigs);

public class ListProjectsQueryHandler : IRequestHandler<ListProjectsQuery, PagedResult<ProjectDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;

    public ListProjectsQueryHandler(IApplicationDbContext context, IAuthorizationService authorizationService)
    {
        _context = context;
        _authorizationService = authorizationService;
    }

    public async Task<PagedResult<ProjectDto>> Handle(ListProjectsQuery request, CancellationToken cancellationToken)
    {
        var accessibleDatabaseIds = await _authorizationService.GetAccessibleDatabaseIdsForPermissionAsync(request.CompanyId, request.UserId, "view", cancellationToken);

        if (accessibleDatabaseIds != null && accessibleDatabaseIds.Count == 0)
        {
            return new PagedResult<ProjectDto>(new List<ProjectDto>(), 0, request.PageNumber, request.PageSize);
        }

        var projectsQuery = _context.Projects.AsNoTracking().Where(p => p.CompanyId == request.CompanyId);

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var search = request.Search.ToLower();
            projectsQuery = projectsQuery.Where(p => p.Name.ToLower().Contains(search) || p.Slug.ToLower().Contains(search));
        }

        if (accessibleDatabaseIds != null)
        {
            var accessibleProjects = await _authorizationService.GetAccessibleProjectIdsForPermissionAsync(request.CompanyId, request.UserId, "view", cancellationToken);

            projectsQuery = projectsQuery.Where(p => accessibleProjects != null && accessibleProjects.Contains(p.Id));
        }

        var totalCount = await projectsQuery.CountAsync(cancellationToken);

        var projects = await projectsQuery
            .OrderByDescending(p => p.CreatedAt)
            .Skip((request.PageNumber - 1) * request.PageSize)
            .Take(request.PageSize)
            .ToListAsync(cancellationToken);
        
        var projectIds = projects.Select(p => p.Id).ToList();

        var databasesQuery = _context.DatabaseInstances.AsNoTracking().Where(d => d.CompanyId == request.CompanyId && projectIds.Contains(d.ProjectId) && !d.IsTemporary);
        if (accessibleDatabaseIds != null)
        {
            databasesQuery = databasesQuery.Where(d => accessibleDatabaseIds.Contains(d.Id));
        }

        var databases = await databasesQuery.ToListAsync(cancellationToken);
        var remoteCounts = new Dictionary<Guid, int>();
        if (_context is IServerAgentDbContext agents &&
            await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
            remoteCounts = await agents.RemotePostgresProvisions.AsNoTracking().Where(x => x.CompanyId == request.CompanyId &&
                projectIds.Contains(x.ProjectId) && x.IsActive && x.CataloguedAtUtc != null)
                .GroupBy(x => x.ProjectId).Select(g => new { ProjectId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.ProjectId, x => x.Count, cancellationToken);

        var items = projects.Select(p =>
        {
            var dbs = databases.Where(d => d.ProjectId == p.Id).ToList();
            var dbCount = dbs.Count + remoteCounts.GetValueOrDefault(p.Id);
            var scCount = dbs.Where(d => d.StorageConfigId.HasValue).Select(d => d.StorageConfigId).Distinct().Count();

            return new ProjectDto(
                p.Id,
                p.Name,
                p.Slug,
                p.Description,
                p.Environment.ToString().ToLower(),
                p.Status.ToString().ToLower(),
                p.CreatedAt,
                p.UpdatedAt,
                new ProjectCountDto(dbCount, scCount)
            );
        }).ToList();

        return new PagedResult<ProjectDto>(items, totalCount, request.PageNumber, request.PageSize);
    }
}
