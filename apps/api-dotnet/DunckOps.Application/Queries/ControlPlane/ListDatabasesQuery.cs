using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Models;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Interfaces.Adapters;
using MediatR;
using Microsoft.EntityFrameworkCore;
using DunckOps.Application.DTOs;

namespace DunckOps.Application.Queries.ControlPlane;

public record ListDatabasesQuery(Guid CompanyId, Guid UserId, Guid? ProjectId = null, string? Search = null, int PageNumber = 1, int PageSize = 10) : IRequest<PagedResult<DatabaseInstanceDto>>;



public class ListDatabasesQueryHandler : IRequestHandler<ListDatabasesQuery, PagedResult<DatabaseInstanceDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IEngineAdapterRegistry _engineAdapterRegistry;

    public ListDatabasesQueryHandler(IApplicationDbContext context, IAuthorizationService authorizationService, IEngineAdapterRegistry engineAdapterRegistry)
    {
        _context = context;
        _authorizationService = authorizationService;
        _engineAdapterRegistry = engineAdapterRegistry;
    }

    public async Task<PagedResult<DatabaseInstanceDto>> Handle(ListDatabasesQuery request, CancellationToken cancellationToken)
    {
        var accessibleDatabaseIds = await _authorizationService.GetAccessibleDatabaseIdsForPermissionAsync(request.CompanyId, request.UserId, "view", cancellationToken);

        if (accessibleDatabaseIds != null && accessibleDatabaseIds.Count == 0)
        {
            return new PagedResult<DatabaseInstanceDto>(new List<DatabaseInstanceDto>(), 0, request.PageNumber, request.PageSize);
        }

        var query = _context.DatabaseInstances
            .AsNoTracking()
            .Include(d => d.Project)
            .Include(d => d.StorageConfig)
            .Include(d => d.ConnectionSecret)
            .Where(d => d.CompanyId == request.CompanyId && !d.IsTemporary);

        if (request.ProjectId.HasValue)
        {
            query = query.Where(d => d.ProjectId == request.ProjectId);
        }

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var search = request.Search.ToLower();
            query = query.Where(d => d.Name.ToLower().Contains(search) || d.DatabaseName.ToLower().Contains(search));
        }

        if (accessibleDatabaseIds != null)
        {
            query = query.Where(d => accessibleDatabaseIds.Contains(d.Id));
        }

        var totalCount = await query.CountAsync(cancellationToken);

        var databases = await query
            .OrderByDescending(d => d.CreatedAt)
            .Skip((request.PageNumber - 1) * request.PageSize)
            .Take(request.PageSize)
            .ToListAsync(cancellationToken);

        var items = new List<DatabaseInstanceDto>();

        foreach (var d in databases)
        {
            // List views must not perform remote database probes per row; detail/test runs full preflight.
            var capabilities = _engineAdapterRegistry.GetStaticCapabilities(d.Engine);
            items.Add(new DatabaseInstanceDto(
                d.Id,
                d.ProjectId,
                d.ServerId,
                d.Name,
                d.Engine.ToString().ToLower(),
                d.Version,
                d.Host,
                d.Port,
                d.DatabaseName,
                d.Status.ToString().ToLower(),
                d.Provider.ToString().ToLower(),
                d.StorageConfigId,
                d.IsClone,
                d.IsTemporary,
                d.ClonedFromId,
                d.LineageRootId,
                d.IsDefaultBranch,
                d.IsProtectedBranch,
                d.BranchRole.ToString().ToLower(),
                d.ComputeProfile.ToString().ToLower(),
                d.PromotedFromId,
                d.PromotedAt,
                d.CreatedAt,
                d.UpdatedAt,
                d.Project != null ? new ProjectSummaryDto(d.Project.Id, d.Project.Name) : null,
                d.StorageConfig != null ? new StorageConfigSummaryDto(d.StorageConfig.Id, d.StorageConfig.Name, d.StorageConfig.Provider.ToString().ToLower(), d.StorageConfig.Status.ToString().ToLower()) : null,
                capabilities,
                null,
                BackupEncryptionEnabled: d.BackupEncryptionSecretId.HasValue,
                ApplyDelaySeconds: d.ApplyDelaySeconds,
                ReplayPaused: d.ReplayPaused,
                ReplayPausedAt: d.ReplayPausedAt
            ) { PublishedBindAddress = d.PublishedBindAddress, PublishedPort = d.PublishedPort, PublicAccessEnabled = d.PublicAccessEnabled, PublicPort = d.PublicPort });
        }

        return new PagedResult<DatabaseInstanceDto>(items, totalCount, request.PageNumber, request.PageSize);
    }
}
