using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.Metrics;

public record GetDatabaseMetricsQuery(Guid CompanyId, Guid UserId, Guid DatabaseId) : IRequest<GetDatabaseMetricsResultDto>;

public record GetDatabaseMetricsResultDto(
    MetricSnapshotDto? LatestSnapshot,
    List<MetricSnapshotDto> History,
    bool AdvancedMetricsEnabled
);

public record MetricSnapshotDto(
    Guid Id,
    int Connections,
    long DatabaseSizeBytes,
    int ArchivedWalCount,
    long ArchivedWalBytes,
    int FailedWalCount,
    DateTime? LastArchivedAt,
    DateTime CollectedAt,
    double? CacheHitRatio,
    int? Deadlocks,
    int? LongRunningTxCount,
    int? IdleInTxCount,
    long? TempFilesBytes
);

public class GetDatabaseMetricsQueryHandler : IRequestHandler<GetDatabaseMetricsQuery, GetDatabaseMetricsResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;

    public GetDatabaseMetricsQueryHandler(IApplicationDbContext context, IAuthorizationService authorizationService)
    {
        _context = context;
        _authorizationService = authorizationService;
    }

    public async Task<GetDatabaseMetricsResultDto> Handle(GetDatabaseMetricsQuery request, CancellationToken cancellationToken)
    {
        var database = await _authorizationService.AssertDatabasePermissionAsync(request.CompanyId, request.UserId, request.DatabaseId, "view", cancellationToken);

        if (database == null) throw new NotFoundException("Database not found or forbidden");

        const bool advancedEnabled = true;

        var history = await _context.MetricSnapshots
            .AsNoTracking()
            .Where(m => m.CompanyId == request.CompanyId && m.DatabaseInstanceId == request.DatabaseId)
            .OrderByDescending(m => m.CollectedAt)
            .Take(100)
            .ToListAsync(cancellationToken);

        var latest = history.FirstOrDefault();

        var latestDto = latest != null ? MapToDto(latest, advancedEnabled) : null;
        var historyDto = history.Select(h => MapToDto(h, advancedEnabled)).ToList();

        return new GetDatabaseMetricsResultDto(latestDto, historyDto, advancedEnabled);
    }

    private static MetricSnapshotDto MapToDto(Domain.Entities.MetricSnapshot m, bool advancedEnabled)
    {
        return new MetricSnapshotDto(
            m.Id,
            m.Connections,
            m.DatabaseSizeBytes,
            m.ArchivedWalCount,
            m.ArchivedWalBytes,
            m.FailedWalCount,
            m.LastArchivedAt,
            m.CollectedAt,
            advancedEnabled ? m.CacheHitRatio : null,
            advancedEnabled ? m.Deadlocks : null,
            advancedEnabled ? m.LongRunningTxCount : null,
            advancedEnabled ? m.IdleInTxCount : null,
            advancedEnabled ? m.TempFilesBytes : null
        );
    }
}
