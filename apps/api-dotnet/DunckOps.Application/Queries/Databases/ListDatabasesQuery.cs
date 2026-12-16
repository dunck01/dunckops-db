using MediatR;
using Microsoft.EntityFrameworkCore;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Models;
using DunckOps.Application.Interfaces;
namespace DunckOps.Application.Queries.Databases;

public record DatabaseSummaryDto(Guid Id, string Name, string Provider, string Host);

public record ListDatabasesQuery(int PageNumber = 1, int PageSize = 10) : IRequest<PagedResult<DatabaseSummaryDto>>;

public class ListDatabasesQueryHandler : IRequestHandler<ListDatabasesQuery, PagedResult<DatabaseSummaryDto>>
{
    private readonly IApplicationDbContext _context;

    public ListDatabasesQueryHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<PagedResult<DatabaseSummaryDto>> Handle(ListDatabasesQuery request, CancellationToken cancellationToken)
    {
        var query = _context.DatabaseInstances.AsNoTracking().Where(db => !db.IsTemporary);

        var totalCount = await query.CountAsync(cancellationToken);

        var databases = await query
            .OrderBy(db => db.Name)
            .Skip((request.PageNumber - 1) * request.PageSize)
            .Take(request.PageSize)
            .Select(db => new { db.Id, db.Name, db.Provider, db.Host })
            .ToListAsync(cancellationToken);

        var items = databases.Select(db => new DatabaseSummaryDto(db.Id, db.Name, db.Provider.ToString(), db.Host)).ToList();

        return new PagedResult<DatabaseSummaryDto>(items, totalCount, request.PageNumber, request.PageSize);
    }
}
