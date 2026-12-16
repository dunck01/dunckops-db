using System.Globalization;

namespace DunckOps.Domain;

// Coverage is evidence, not a repair. A hole between verified segments is a gap.
// Bytes after the last contiguous verified segment are uncovered, not proof of non-dispatch.
public static class RemotePostgresWalCoverage
{
    public const int MaximumReplaySegments = 32;

    public sealed record Segment(uint Timeline, ulong Index, string Name);
    public sealed record Assessment(
        string Status,
        string? StartLsn,
        string? EndLsn,
        string? CoveredUntilLsn,
        int VerifiedSegments,
        int GapCount,
        bool PointInBackupRange,
        bool ReplayRequired);

    public static bool TryParseLsn(string? text, out ulong lsn)
    {
        lsn = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var slash = text.IndexOf('/');
        if (slash is <= 0 or > 8 || slash != text.LastIndexOf('/') || text.Length - slash - 1 is < 1 or > 8) return false;
        foreach (var character in text)
        {
            if (character != '/' && !Uri.IsHexDigit(character)) return false;
        }
        if (!uint.TryParse(text.AsSpan(0, slash), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var high) ||
            !uint.TryParse(text.AsSpan(slash + 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var low)) return false;
        lsn = ((ulong)high << 32) | low;
        return true;
    }

    public static string FormatLsn(ulong lsn) =>
        string.Create(CultureInfo.InvariantCulture, $"{lsn >> 32:X}/{lsn & uint.MaxValue:X}");

    public static bool ValidSegmentBytes(long segmentBytes) =>
        segmentBytes is >= 1024 * 1024 and <= 64 * 1024 * 1024 && (segmentBytes & (segmentBytes - 1)) == 0 &&
        0x1_0000_0000L % segmentBytes == 0;

    public static bool TryParseSegment(string? name, long segmentBytes, out Segment segment)
    {
        segment = null!;
        if (!ValidSegmentBytes(segmentBytes) || string.IsNullOrWhiteSpace(name)) return false;
        var file = name.Replace('\\', '/');
        var slash = file.LastIndexOf('/');
        file = slash >= 0 ? file[(slash + 1)..] : file;
        if (file.Length != 24) return false;
        foreach (var character in file)
        {
            if (!Uri.IsHexDigit(character)) return false;
        }
        var timeline = uint.Parse(file.AsSpan(0, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var logId = uint.Parse(file.AsSpan(8, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var seg = uint.Parse(file.AsSpan(16, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var perLog = 0x1_0000_0000UL / (ulong)segmentBytes;
        if (seg >= perLog) return false;
        segment = new Segment(timeline, logId * perLog + seg, file.ToUpperInvariant());
        return true;
    }

    public static Segment SegmentContaining(ulong lsn, uint timeline, long segmentBytes)
    {
        var perLog = 0x1_0000_0000UL / (ulong)segmentBytes;
        var index = lsn / (ulong)segmentBytes;
        return new Segment(timeline, index, $"{timeline:X8}{index / perLog:X8}{index % perLog:X8}");
    }

    public static Assessment Assess(long? segmentBytes, int? timeline, string? startLsn, string? endLsn,
        IEnumerable<string> verifiedWalNames, string? targetLsn)
    {
        if (segmentBytes is null || !ValidSegmentBytes(segmentBytes.Value) || timeline is null or < 1 ||
            !TryParseLsn(startLsn, out var start) || !TryParseLsn(endLsn, out var end) || end < start)
            return new("insufficient_evidence", startLsn, endLsn, null, 0, 0, false, false);

        var verified = new SortedDictionary<ulong, Segment>();
        foreach (var name in verifiedWalNames)
        {
            if (TryParseSegment(name, segmentBytes.Value, out var segment) && segment.Timeline == (uint)timeline.Value)
                verified[segment.Index] = segment;
        }
        var gaps = 0;
        ulong? previous = null;
        foreach (var index in verified.Keys)
        {
            if (previous is not null && index > previous.Value + 1)
                gaps += (int)Math.Min(int.MaxValue, index - previous.Value - 1);
            previous = index;
        }

        var endSegment = SegmentContaining(end, (uint)timeline.Value, segmentBytes.Value);
        var covered = end;
        var contiguous = true;
        if (verified.Count > 0 && verified.Keys.Max() >= endSegment.Index)
        {
            for (var index = endSegment.Index; index <= verified.Keys.Max(); index++)
            {
                if (!verified.ContainsKey(index)) { contiguous = false; break; }
                var segmentEnd = (index + 1) * (ulong)segmentBytes.Value - 1;
                if (segmentEnd > covered) covered = segmentEnd;
            }
        }
        var status = gaps > 0 || !contiguous ? "gap" : verified.Count == 0 ? "backup_only" : "contiguous";
        if (!TryParseLsn(targetLsn, out var target))
            return new(status, FormatLsn(start), FormatLsn(end), FormatLsn(covered), verified.Count, gaps, false, false);
        if (target < start || target > covered)
            return new("uncovered", FormatLsn(start), FormatLsn(end), FormatLsn(covered), verified.Count, gaps, false, false);
        var inBackup = target <= end;
        if (!inBackup)
        {
            var needed = SegmentContaining(target, (uint)timeline.Value, segmentBytes.Value).Index - endSegment.Index + 1;
            if (needed > MaximumReplaySegments)
                return new("replay_limit", FormatLsn(start), FormatLsn(end), FormatLsn(covered), verified.Count, gaps, false, true);
            if (status == "gap")
                return new("gap", FormatLsn(start), FormatLsn(end), FormatLsn(covered), verified.Count, gaps, false, true);
        }
        return new("covered", FormatLsn(start), FormatLsn(end), FormatLsn(covered), verified.Count, gaps, inBackup, !inBackup);
    }
}
