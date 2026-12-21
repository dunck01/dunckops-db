using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Common.Security;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.Metrics;

public record GetQueryPerformanceTrendingQuery(
    Guid CompanyId,
    Guid UserId,
    Guid DatabaseId,
    string Period = "24h",
    int TopN = 10
) : IRequest<QueryPerformanceTrendingResultDto>;

public record QueryPerformanceTrendingResultDto(
    List<QueryPerformanceTrendDto> Trends,
    bool AdvancedMetricsEnabled
);

public record QueryPerformanceTrendDto(
    string QueryHash,
    string QueryText,
    long TotalCalls,
    double TotalTimeMs,
    double AverageMeanTimeMs,
    double MaxTimeMs,
    double MinTimeMs,
    long TotalRows,
    long SharedBlksHit,
    long SharedBlksRead,
    List<QueryPerformanceHistoryPointDto> History
);

public record QueryPerformanceHistoryPointDto(
    DateTime CollectedAt,
    double MeanTimeMs,
    long Calls
);

public class GetQueryPerformanceTrendingQueryHandler : IRequestHandler<GetQueryPerformanceTrendingQuery, QueryPerformanceTrendingResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;

    public GetQueryPerformanceTrendingQueryHandler(IApplicationDbContext context, IAuthorizationService authorizationService)
    {
        _context = context;
        _authorizationService = authorizationService;
    }

    public async Task<QueryPerformanceTrendingResultDto> Handle(GetQueryPerformanceTrendingQuery request, CancellationToken cancellationToken)
    {
        var database = await _authorizationService.AssertDatabasePermissionAsync(
            request.CompanyId,
            request.UserId,
            request.DatabaseId,
            PermissionNames.DataRead,
            cancellationToken);

        if (database == null) throw new NotFoundException("Database not found or forbidden");

        const bool advancedEnabled = true;
        if (!advancedEnabled)
        {
            return new QueryPerformanceTrendingResultDto(new List<QueryPerformanceTrendDto>(), false);
        }

        var cutoff = request.Period.ToLower() switch
        {
            "1h" => DateTime.UtcNow.AddHours(-1),
            "6h" => DateTime.UtcNow.AddHours(-6),
            "24h" => DateTime.UtcNow.AddHours(-24),
            "7d" => DateTime.UtcNow.AddDays(-7),
            "30d" => DateTime.UtcNow.AddDays(-30),
            _ => DateTime.UtcNow.AddHours(-24)
        };

        // The last collection before the window is the baseline for each query's counters.
        var baselineAt = await _context.QueryPerformanceSnapshots
            .AsNoTracking()
            .Where(q => q.CompanyId == request.CompanyId &&
                        q.DatabaseInstanceId == request.DatabaseId &&
                        q.CollectedAt < cutoff)
            .MaxAsync(q => (DateTime?)q.CollectedAt, cancellationToken);
        var loadFrom = baselineAt ?? cutoff;

        var snapshots = await _context.QueryPerformanceSnapshots
            .AsNoTracking()
            .Where(q => q.CompanyId == request.CompanyId &&
                        q.DatabaseInstanceId == request.DatabaseId &&
                        q.CollectedAt >= loadFrom)
            .OrderBy(q => q.CollectedAt)
            .ToListAsync(cancellationToken);

        // Snapshots collected before the filter existed may still hold internal statements.
        snapshots = snapshots
            .Where(q => !InternalQueryFilter.IsInternal(q.QueryText))
            .ToList();

        var trends = QueryPerformanceAggregator.Aggregate(snapshots, cutoff, request.TopN);
        return new QueryPerformanceTrendingResultDto(trends, true);
    }
}
