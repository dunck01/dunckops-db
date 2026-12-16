using MediatR;
using Microsoft.EntityFrameworkCore;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;

namespace DunckOps.Application.Queries.Databases;

public record DatabaseDetailsDto(Guid Id, string Name, string Provider, string Host, int Port, string Status);

public record GetDatabaseDetailsQuery(Guid DatabaseId) : IRequest<DatabaseDetailsDto?>;

public class GetDatabaseDetailsQueryHandler : IRequestHandler<GetDatabaseDetailsQuery, DatabaseDetailsDto?>
{
    private readonly IApplicationDbContext _context;

    public GetDatabaseDetailsQueryHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<DatabaseDetailsDto?> Handle(GetDatabaseDetailsQuery request, CancellationToken cancellationToken)
    {
        var db = await _context.DatabaseInstances.AsNoTracking()
            .Where(x => x.Id == request.DatabaseId)
            .Select(x => new { x.Id, x.Name, x.Provider, x.Host, x.Port, x.Status })
            .FirstOrDefaultAsync(cancellationToken);

        if (db == null) return null;

        return new DatabaseDetailsDto(db.Id, db.Name, db.Provider.ToString(), db.Host, db.Port, db.Status.ToString());
    }
}
