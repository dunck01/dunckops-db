using DunckOps.Application.Queries.Metrics;
using DunckOps.Domain.Entities;
using FluentAssertions;
using Xunit;

namespace DunckOps.Application.Tests.Queries;

public sealed class QueryPerformanceAggregatorTests
{
    private static readonly DateTime Now = new(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);

    private static QueryPerformanceSnapshot Snap(string hash, DateTime at, long calls, double totalMs,
        double minMs = 1, double maxMs = 50, long rows = 0, long hit = 0, long read = 0) => new()
    {
        QueryHash = hash,
        QueryText = $"SELECT * FROM t_{hash}",
        Calls = calls,
        TotalTimeMs = totalMs,
        MeanTimeMs = calls > 0 ? totalMs / calls : 0,
        MinTimeMs = minMs,
        MaxTimeMs = maxMs,
        Rows = rows,
        SharedBlksHit = hit,
        SharedBlksRead = read,
        CollectedAt = at,
    };

    [Fact]
    public void Window_counts_only_what_ran_inside_it_and_shows_the_latency_gain_after_an_index()
    {
        // 20 calls at 20 ms each before the index (hours ago), then 10 calls at 2 ms each in the last hour.
        var snapshots = new[]
        {
            Snap("q", Now.AddHours(-23), 100, 1000),
            Snap("q", Now.AddHours(-5), 110, 1200),
            Snap("q", Now.AddHours(-3), 120, 1400),
            Snap("q", Now.AddMinutes(-65), 120, 1400),
            Snap("q", Now.AddMinutes(-30), 125, 1410),
            Snap("q", Now, 130, 1420),
        };

        var lastHour = QueryPerformanceAggregator.Aggregate(snapshots, Now.AddHours(-1), 10).Single();
        lastHour.TotalCalls.Should().Be(10);
        lastHour.TotalTimeMs.Should().BeApproximately(20, 1e-9);
        lastHour.AverageMeanTimeMs.Should().BeApproximately(2, 1e-9);

        var lastDay = QueryPerformanceAggregator.Aggregate(snapshots, Now.AddHours(-24), 10).Single();
        lastDay.TotalCalls.Should().Be(30);
        lastDay.TotalTimeMs.Should().BeApproximately(420, 1e-9);
        lastDay.AverageMeanTimeMs.Should().BeApproximately(14, 1e-9);
        lastDay.History.Select(p => p.MeanTimeMs).Should().Equal(20, 20, 2, 2);
    }

    [Fact]
    public void Statistics_reset_or_restart_inside_the_window_never_produces_negative_values()
    {
        var snapshots = new[]
        {
            Snap("q", Now.AddMinutes(-70), 500, 5000, rows: 900, hit: 800, read: 100),
            Snap("q", Now.AddMinutes(-40), 520, 5200, rows: 940, hit: 840, read: 110),
            // pg_stat_statements_reset() / restart: counters start over.
            Snap("q", Now.AddMinutes(-20), 4, 30, rows: 8, hit: 6, read: 2),
            Snap("q", Now, 10, 90, rows: 20, hit: 16, read: 4),
        };

        var trend = QueryPerformanceAggregator.Aggregate(snapshots, Now.AddHours(-1), 10).Single();

        trend.TotalCalls.Should().Be(20 + 4 + 6);
        trend.TotalTimeMs.Should().BeApproximately(200 + 30 + 60, 1e-9);
        trend.TotalRows.Should().Be(40 + 8 + 12);
        trend.SharedBlksHit.Should().Be(40 + 6 + 10);
        trend.SharedBlksRead.Should().Be(10 + 2 + 2);
        trend.History.Should().OnlyContain(p => p.Calls > 0 && p.MeanTimeMs >= 0);
    }

    [Fact]
    public void Query_without_calls_in_the_last_hour_is_left_out_of_the_hour_window()
    {
        var snapshots = new[]
        {
            Snap("idle", Now.AddHours(-6), 50, 500),
            Snap("idle", Now.AddHours(-2), 80, 800),
            Snap("idle", Now.AddMinutes(-30), 80, 800),
            Snap("idle", Now, 80, 800),
            Snap("busy", Now.AddMinutes(-30), 10, 10),
            Snap("busy", Now, 15, 15),
        };

        var lastHour = QueryPerformanceAggregator.Aggregate(snapshots, Now.AddHours(-1), 10);
        lastHour.Select(t => t.QueryHash).Should().Equal("busy");

        var lastDay = QueryPerformanceAggregator.Aggregate(snapshots, Now.AddHours(-24), 10);
        lastDay.Select(t => t.QueryHash).Should().Equal("idle", "busy");
    }

    [Fact]
    public void Average_time_is_always_total_time_divided_by_calls()
    {
        // Uneven intervals: an unweighted mean of means would give a different number.
        var snapshots = new[]
        {
            Snap("q", Now.AddHours(-20), 0, 0),
            Snap("q", Now.AddHours(-10), 2, 100),
            Snap("q", Now.AddHours(-5), 30, 210.2),
            Snap("q", Now, 30, 210.2),
        };

        var trend = QueryPerformanceAggregator.Aggregate(snapshots, Now.AddHours(-24), 10).Single();

        trend.TotalCalls.Should().Be(30);
        trend.TotalTimeMs.Should().BeApproximately(210.2, 1e-9);
        trend.AverageMeanTimeMs.Should().BeApproximately(trend.TotalTimeMs / trend.TotalCalls, 1e-12);
        trend.AverageMeanTimeMs.Should().BeApproximately(7.0067, 1e-3);
    }
}
