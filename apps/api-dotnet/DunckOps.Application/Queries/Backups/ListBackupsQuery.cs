using MediatR;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Models;
using DunckOps.Application.Interfaces;

namespace DunckOps.Application.Queries.Backups;

public record BackupSummaryDto(Guid Id, Guid DatabaseId, string Status, string Type, DateTime CreatedAt);

public record ListBackupsQuery(Guid DatabaseId, int PageNumber = 1, int PageSize = 10) : IRequest<PagedResult<BackupSummaryDto>>;

public class ListBackupsQueryHandler : IRequestHandler<ListBackupsQuery, PagedResult<BackupSummaryDto>>
{
    private readonly IApplicationDbContext _context;

    public ListBackupsQueryHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<PagedResult<BackupSummaryDto>> Handle(ListBackupsQuery request, CancellationToken cancellationToken)
    {
        var query = _context.Backups.AsNoTracking()
            .Where(b => b.DatabaseInstanceId == request.DatabaseId);

        var totalCount = await query.CountAsync(cancellationToken);

        var backups = await query
            .OrderByDescending(b => b.CreatedAt)
            .Skip((request.PageNumber - 1) * request.PageSize)
            .Take(request.PageSize)
            .Select(b => new { b.Id, b.DatabaseInstanceId, b.Status, b.Type, b.CreatedAt })
            .ToListAsync(cancellationToken);

        var items = backups.Select(b => new BackupSummaryDto(b.Id, b.DatabaseInstanceId, b.Status.ToString(), b.Type.ToString(), b.CreatedAt)).ToList();

        return new PagedResult<BackupSummaryDto>(items, totalCount, request.PageNumber, request.PageSize);
    }
}
