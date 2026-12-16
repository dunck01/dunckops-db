using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.EngineCatalog;

public sealed record EngineSnapshotView(Guid Id, Guid SourceId, Guid SnapshotId, string Engine,
    string Format, string State, long SizeBytes, DateTime NativeCreatedAtUtc,
    DateTime? RetentionUntilUtc, bool RestoreValidated);

public sealed record ListEngineSnapshotsQuery(Guid CompanyId, Guid UserId, Guid? SourceId, int Limit = 50)
    : IRequest<IReadOnlyList<EngineSnapshotView>>;
public sealed record GetEngineSnapshotQuery(Guid CompanyId, Guid UserId, Guid Id) : IRequest<EngineSnapshotView?>;

public sealed class EngineCatalogQueryHandlers(IEngineDbContext context, IAuthorizationService authorization)
    : IRequestHandler<ListEngineSnapshotsQuery, IReadOnlyList<EngineSnapshotView>>,
      IRequestHandler<GetEngineSnapshotQuery, EngineSnapshotView?>
{
    private async Task Authorize(Guid companyId, Guid userId, CancellationToken ct)
    {
        if (!await authorization.HasRoleAtLeastAsync(companyId, userId, "admin", ct)) throw new ForbiddenException();
    }

    public async Task<IReadOnlyList<EngineSnapshotView>> Handle(ListEngineSnapshotsQuery request, CancellationToken ct)
    {
        await Authorize(request.CompanyId, request.UserId, ct);
        return await context.EngineSnapshots.AsNoTracking()
            .Where(item => item.CompanyId == request.CompanyId &&
                (request.SourceId == null || item.SourceId == request.SourceId))
            .OrderByDescending(item => item.NativeCreatedAtUtc).ThenBy(item => item.Id)
            .Take(Math.Clamp(request.Limit, 1, 100))
            .Select(item => new EngineSnapshotView(item.Id, item.SourceId, item.SnapshotId, item.Engine,
                item.Format, item.State, item.SizeBytes, item.NativeCreatedAtUtc, item.RetentionUntilUtc, item.RestoreValidated))
            .ToListAsync(ct);
    }

    public async Task<EngineSnapshotView?> Handle(GetEngineSnapshotQuery request, CancellationToken ct)
    {
        await Authorize(request.CompanyId, request.UserId, ct);
        return await context.EngineSnapshots.AsNoTracking()
            .Where(item => item.CompanyId == request.CompanyId && item.Id == request.Id)
            .Select(item => new EngineSnapshotView(item.Id, item.SourceId, item.SnapshotId, item.Engine,
                item.Format, item.State, item.SizeBytes, item.NativeCreatedAtUtc, item.RetentionUntilUtc, item.RestoreValidated))
            .FirstOrDefaultAsync(ct);
    }
}
