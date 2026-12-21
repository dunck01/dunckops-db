using System;
using System.Collections.Generic;
using System.Linq;
using DunckOps.Domain.Entities;

namespace DunckOps.Application.Queries.Metrics;

/// <summary>
/// Turns cumulative pg_stat_statements snapshots into what actually ran inside a window.
/// Each query's counters are differenced between consecutive snapshots; the last snapshot
/// before the window (or, without one, the first inside it) is only the baseline, so history
/// collected before the window never counts. A counter that goes down (server restart or
/// pg_stat_statements_reset()) starts a new segment: the current value is what ran since then.
/// </summary>
public static class QueryPerformanceAggregator
{
    public static List<QueryPerformanceTrendDto> Aggregate(
        IEnumerable<QueryPerformanceSnapshot> snapshots,
        DateTime windowStart,
        int topN)
    {
        var trends = new List<QueryPerformanceTrendDto>();

        foreach (var group in snapshots.GroupBy(s => s.QueryHash))
        {
            var ordered = group.OrderBy(s => s.CollectedAt).ToList();
            QueryPerformanceSnapshot? previous = null;
            long calls = 0, rows = 0, blksHit = 0, blksRead = 0;
            double totalTime = 0;
            double? min = null, max = null;
            var history = new List<QueryPerformanceHistoryPointDto>();

            foreach (var current in ordered)
            {
                if (previous is null || current.CollectedAt < windowStart)
                {
                    previous = current;
                    continue;
                }

                var reset = current.Calls < previous.Calls || current.TotalTimeMs < previous.TotalTimeMs;
                var deltaCalls = reset ? current.Calls : current.Calls - previous.Calls;
                var deltaTime = reset ? current.TotalTimeMs : current.TotalTimeMs - previous.TotalTimeMs;
                var deltaRows = reset ? current.Rows : Math.Max(current.Rows - previous.Rows, 0);
                var deltaHit = reset ? current.SharedBlksHit : Math.Max(current.SharedBlksHit - previous.SharedBlksHit, 0);
                var deltaRead = reset ? current.SharedBlksRead : Math.Max(current.SharedBlksRead - previous.SharedBlksRead, 0);
                previous = current;

                if (deltaCalls <= 0)
                {
                    continue;
                }

                calls += deltaCalls;
                totalTime += deltaTime;
                rows += deltaRows;
                blksHit += deltaHit;
                blksRead += deltaRead;
                // pg_stat_statements keeps min/max since its last reset, not per interval.
                min = min is null ? current.MinTimeMs : Math.Min(min.Value, current.MinTimeMs);
                max = max is null ? current.MaxTimeMs : Math.Max(max.Value, current.MaxTimeMs);
                history.Add(new QueryPerformanceHistoryPointDto(current.CollectedAt, deltaTime / deltaCalls, deltaCalls));
            }

            if (calls <= 0)
            {
                continue;
            }

            trends.Add(new QueryPerformanceTrendDto(
                group.Key,
                ordered[^1].QueryText,
                calls,
                totalTime,
                totalTime / calls,
                max ?? 0,
                min ?? 0,
                rows,
                blksHit,
                blksRead,
                history));
        }

        return trends
            .OrderByDescending(t => t.TotalTimeMs)
            .Take(Math.Clamp(topN, 1, 50))
            .ToList();
    }
}
