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

        var snapshots = await _context.QueryPerformanceSnapshots
            .AsNoTracking()
            .Where(q => q.CompanyId == request.CompanyId &&
                        q.DatabaseInstanceId == request.DatabaseId &&
                        q.CollectedAt >= cutoff)
            .OrderBy(q => q.CollectedAt)
            .ToListAsync(cancellationToken);

        // Snapshots collected before the filter existed may still hold internal statements.
        snapshots = snapshots
            .Where(q => !InternalQueryFilter.IsInternal(q.QueryText))
            .ToList();

        if (!snapshots.Any())
        {
            return new QueryPerformanceTrendingResultDto(new List<QueryPerformanceTrendDto>(), true);
        }

        var topN = Math.Clamp(request.TopN, 1, 50);
        var querySummary = snapshots
            .GroupBy(q => q.QueryHash)
            .Select(g =>
            {
                var ordered = g.OrderBy(q => q.CollectedAt).ToList();
                return new
                {
                    QueryHash = g.Key,
                    QueryText = ordered.Last().QueryText,
                    TotalCalls = CalculateCounterDelta(ordered.Select(q => q.Calls)),
                    TotalTimeMs = CalculateCounterDelta(ordered.Select(q => q.TotalTimeMs)),
                    AverageMeanTimeMs = ordered.Average(q => q.MeanTimeMs),
                    MaxTimeMs = ordered.Max(q => q.MaxTimeMs),
                    MinTimeMs = ordered.Min(q => q.MinTimeMs),
                    TotalRows = CalculateCounterDelta(ordered.Select(q => q.Rows)),
                    SharedBlksHit = CalculateCounterDelta(ordered.Select(q => q.SharedBlksHit)),
                    SharedBlksRead = CalculateCounterDelta(ordered.Select(q => q.SharedBlksRead))
                };
            })
            .OrderByDescending(x => x.TotalTimeMs)
            .Take(topN)
            .ToList();

        var trends = new List<QueryPerformanceTrendDto>();

        foreach (var summary in querySummary)
        {
            var querySnapshots = snapshots
                .Where(q => q.QueryHash == summary.QueryHash)
                .OrderBy(q => q.CollectedAt)
                .ToList();

            long? previousCalls = null;
            var historyPoints = querySnapshots
                .Select(q =>
                {
                    var calls = previousCalls.HasValue && q.Calls >= previousCalls.Value
                        ? q.Calls - previousCalls.Value
                        : q.Calls;
                    previousCalls = q.Calls;
                    return new QueryPerformanceHistoryPointDto(q.CollectedAt, q.MeanTimeMs, calls);
                })
                .ToList();

            trends.Add(new QueryPerformanceTrendDto(
                summary.QueryHash,
                summary.QueryText,
                summary.TotalCalls,
                summary.TotalTimeMs,
                summary.AverageMeanTimeMs,
                summary.MaxTimeMs,
                summary.MinTimeMs,
                summary.TotalRows,
                summary.SharedBlksHit,
                summary.SharedBlksRead,
                historyPoints
            ));
        }

        return new QueryPerformanceTrendingResultDto(trends, true);
    }

    private static long CalculateCounterDelta(IEnumerable<long> values)
    {
        long? previous = null;
        long total = 0;

        foreach (var value in values)
        {
            total += previous.HasValue && value >= previous.Value
                ? value - previous.Value
                : value;
            previous = value;
        }

        return total;
    }

    private static double CalculateCounterDelta(IEnumerable<double> values)
    {
        double? previous = null;
        double total = 0;

        foreach (var value in values)
        {
            total += previous.HasValue && value >= previous.Value
                ? value - previous.Value
                : value;
            previous = value;
        }

        return total;
    }
}
