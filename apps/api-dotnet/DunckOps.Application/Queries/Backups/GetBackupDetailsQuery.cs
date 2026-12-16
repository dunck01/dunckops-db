using MediatR;
using Microsoft.EntityFrameworkCore;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;

namespace DunckOps.Application.Queries.Backups;

public record BackupDetailsDto(Guid Id, Guid DatabaseId, string Status, string Type, string? StoragePath, DateTime CreatedAt);

public record GetBackupDetailsQuery(Guid BackupId) : IRequest<BackupDetailsDto?>;

public class GetBackupDetailsQueryHandler : IRequestHandler<GetBackupDetailsQuery, BackupDetailsDto?>
{
    private readonly IApplicationDbContext _context;

    public GetBackupDetailsQueryHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<BackupDetailsDto?> Handle(GetBackupDetailsQuery request, CancellationToken cancellationToken)
    {
        var backup = await _context.Backups
            .AsNoTracking()
            .Where(b => b.Id == request.BackupId)
            .Select(b => new { b.Id, b.DatabaseInstanceId, b.Status, b.Type, b.StoragePath, b.CreatedAt })
            .FirstOrDefaultAsync(cancellationToken);

        if (backup == null) return null;

        return new BackupDetailsDto(backup.Id, backup.DatabaseInstanceId, backup.Status.ToString(), backup.Type.ToString(), backup.StoragePath, backup.CreatedAt);
    }
}
