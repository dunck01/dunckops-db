using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Models;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.ControlPlane;

public record GetAuditLogsQuery(
    Guid CompanyId,
    Guid UserId,
    Guid? ProjectId = null,
    string? Action = null,
    string? EntityType = null,
    Guid? FilterUserId = null,
    Guid? DatabaseInstanceId = null,
    string? Search = null,
    DateTime? From = null,
    DateTime? To = null,
    int PageNumber = 1,
    int PageSize = 50) : IRequest<PagedResult<AuditLogDto>>;

public record AuditLogDto(
    Guid Id,
    string Action,
    string EntityType,
    Guid? EntityId,
    string? Metadata,
    string? IpAddress,
    string? UserAgent,
    Guid? ProjectId,
    Guid? UserId,
    Guid? ApiKeyId,
    DateTime CreatedAt,
    string? UserName,
    string? UserEmail,
    string? ProjectName,
    string? DatabaseName,
    string? EntityLabel
);

public class GetAuditLogsQueryHandler : IRequestHandler<GetAuditLogsQuery, PagedResult<AuditLogDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;

    public GetAuditLogsQueryHandler(IApplicationDbContext context, IAuthorizationService authorizationService)
    {
        _context = context;
        _authorizationService = authorizationService;
    }

    public async Task<PagedResult<AuditLogDto>> Handle(GetAuditLogsQuery request, CancellationToken cancellationToken)
    {
        var accessibleDatabaseIds = await _authorizationService.GetAccessibleDatabaseIdsForPermissionAsync(request.CompanyId, request.UserId, "view_audit_logs", cancellationToken);

        if (accessibleDatabaseIds != null && accessibleDatabaseIds.Count == 0)
        {
            return new PagedResult<AuditLogDto>(new List<AuditLogDto>(), 0, request.PageNumber, request.PageSize);
        }

        var query = _context.AuditLogs.AsNoTracking().Where(a => a.CompanyId == request.CompanyId);

        if (request.ProjectId.HasValue)
        {
            query = query.Where(a => a.ProjectId == request.ProjectId.Value);
        }

        if (!string.IsNullOrWhiteSpace(request.Action))
        {
            query = query.Where(a => a.Action == request.Action);
        }

        if (!string.IsNullOrWhiteSpace(request.EntityType))
        {
            query = query.Where(a => a.EntityType == request.EntityType);
        }

        if (request.FilterUserId.HasValue)
        {
            query = query.Where(a => a.UserId == request.FilterUserId.Value);
        }

        if (request.DatabaseInstanceId.HasValue)
        {
            query = query.Where(a => a.EntityId == request.DatabaseInstanceId.Value);
        }

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var search = request.Search.Trim().ToLower();
            query = query.Where(a =>
                a.Action.ToLower().Contains(search) ||
                a.EntityType.ToLower().Contains(search) ||
                (a.Metadata != null && a.Metadata.ToLower().Contains(search)) ||
                (a.IpAddress != null && a.IpAddress.ToLower().Contains(search)) ||
                (a.UserAgent != null && a.UserAgent.ToLower().Contains(search)) ||
                (a.User != null && (
                    a.User.Name.ToLower().Contains(search) ||
                    a.User.Email.ToLower().Contains(search)
                )) ||
                (a.Project != null && a.Project.Name.ToLower().Contains(search)) ||
                (a.EntityId != null && _context.DatabaseInstances.Any(d =>
                    d.CompanyId == request.CompanyId &&
                    d.Id == a.EntityId.Value &&
                    (
                        d.Name.ToLower().Contains(search) ||
                        d.DatabaseName.ToLower().Contains(search) ||
                        d.Host.ToLower().Contains(search)
                    )
                )) ||
                (a.EntityId != null && _context.Projects.Any(p =>
                    p.CompanyId == request.CompanyId &&
                    p.Id == a.EntityId.Value &&
                    p.Name.ToLower().Contains(search)
                ))
            );
        }

        if (request.From.HasValue)
        {
            query = query.Where(a => a.CreatedAt >= request.From.Value);
        }

        if (request.To.HasValue)
        {
            query = query.Where(a => a.CreatedAt <= request.To.Value);
        }

        if (accessibleDatabaseIds != null)
        {
            var accessibleProjects = await _authorizationService.GetAccessibleProjectIdsForPermissionAsync(request.CompanyId, request.UserId, "view_audit_logs", cancellationToken);

            // Um usuário restrito só pode ver os logs que pertençam aos projetos que ele tem acesso.
            // Logs de sistema "company-wide" (ProjectId == null) não são exibidos a não ser que ele próprio seja o alvo (UserId).
            query = query.Where(a =>
                (a.ProjectId != null && accessibleProjects != null && accessibleProjects.Contains(a.ProjectId.Value)) ||
                (a.UserId == request.UserId)
            );
        }

        var totalCount = await query.CountAsync(cancellationToken);

        var logs = await query
            .OrderByDescending(a => a.CreatedAt)
            .Skip((request.PageNumber - 1) * request.PageSize)
            .Take(request.PageSize)
            .Select(a => new AuditLogDto(
                a.Id,
                a.Action,
                a.EntityType,
                a.EntityId,
                a.Metadata,
                a.IpAddress,
                a.UserAgent,
                a.ProjectId,
                a.UserId,
                a.ApiKeyId,
                a.CreatedAt,
                a.User != null ? a.User.Name : null,
                a.User != null ? a.User.Email : null,
                a.Project != null ? a.Project.Name : null,
                _context.DatabaseInstances
                    .Where(d => d.CompanyId == request.CompanyId && d.Id == a.EntityId)
                    .Select(d => d.Name)
                    .FirstOrDefault(),
                _context.DatabaseInstances
                    .Where(d => d.CompanyId == request.CompanyId && d.Id == a.EntityId)
                    .Select(d => d.Name)
                    .FirstOrDefault() ??
                _context.Projects
                    .Where(p => p.CompanyId == request.CompanyId && p.Id == a.EntityId)
                    .Select(p => p.Name)
                    .FirstOrDefault()
            ))
            .ToListAsync(cancellationToken);

        return new PagedResult<AuditLogDto>(logs, totalCount, request.PageNumber, request.PageSize);
    }
}
