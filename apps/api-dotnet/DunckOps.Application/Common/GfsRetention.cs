using System.Globalization;

namespace DunckOps.Application.Common;

// Grandfather-father-son retention: keep the newest backup of each of the last N days, weeks (ISO) and months that have
// backups. The newest backup is always kept. Input is newest first; the result holds indexes into it.
public static class GfsRetention
{
    public static (HashSet<int> Keep, int DailyWindow) Select(IReadOnlyList<DateTime> newestFirst, int daily, int weekly, int monthly, int hourly = 0, int yearly = 0)
    {
        var keep = new HashSet<int>();
        if (newestFirst.Count == 0) return (keep, 0);
        keep.Add(0);
        var dailyWindow = 1;
        int Bucket(Func<DateTime, string> key, int limit)
        {
            var seen = new HashSet<string>();
            var last = -1;
            for (var i = 0; i < newestFirst.Count && limit > 0; i++)
            {
                if (seen.Count == limit && !seen.Contains(key(newestFirst[i]))) break;
                if (seen.Add(key(newestFirst[i]))) { keep.Add(i); }
                last = i;
            }
            return last;
        }
        // Everything inside the daily window stays (continuous PITR); weekly and monthly add older points only.
        dailyWindow = Math.Max(dailyWindow, Bucket(t => t.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), daily) + 1);
        Bucket(t => t.ToString("yyyy-MM-dd HH", CultureInfo.InvariantCulture), hourly);
        Bucket(t => t.ToString("yyyy", CultureInfo.InvariantCulture), yearly);
        Bucket(t => $"{ISOWeek.GetYear(t)}-W{ISOWeek.GetWeekOfYear(t)}", weekly);
        Bucket(t => t.ToString("yyyy-MM", CultureInfo.InvariantCulture), monthly);
        for (var i = 0; i < dailyWindow; i++) keep.Add(i);
        return (keep, dailyWindow);
    }

    // Age of the oldest point the rule can keep, to check against the plan's retention limit.
    public static int SpanDays(int daily, int weekly, int monthly, int hourly = 0, int yearly = 0) => Math.Max(Math.Max((hourly + 23) / 24, yearly * 366), Math.Max(daily, Math.Max(weekly * 7, monthly * 31)));
}
