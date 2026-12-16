using System;

namespace DunckOps.Domain.Extensions;

public static class DateTimeExtensions
{
    public static string FormatForPostgresRecoveryTargetTime(this DateTime dateTime)
    {
        var utc = dateTime.ToUniversalTime();
        return utc.ToString("yyyy-MM-dd HH:mm:ss.ffffff") + " UTC";
    }

    public static string? NormalizeRestorePointForPostgres(string? restorePoint)
    {
        if (string.IsNullOrWhiteSpace(restorePoint)) return null;
        if (restorePoint.Equals("latest", StringComparison.OrdinalIgnoreCase)) return null;
        if (restorePoint.Equals("current", StringComparison.OrdinalIgnoreCase)) return null;

        if (DateTime.TryParse(restorePoint, out var parsed))
        {
            return parsed.FormatForPostgresRecoveryTargetTime();
        }
        return restorePoint;
    }
}
