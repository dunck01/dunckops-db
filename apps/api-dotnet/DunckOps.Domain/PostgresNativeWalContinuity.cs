using System.Globalization;

namespace DunckOps.Domain;

// Distribution of observed long headers only, NOT validated WAL records or a
// proven base recovery range. Declared start/finish use [start, finish).
public static class PostgresNativeWalContinuity
{
    public const int MaximumAssessedSegments = 4096;

    public sealed record WalHeader(string SystemIdentifier, int PgMajor, long Timeline, long SegmentBytes, string PageAddressLsn);
    public sealed record Assessment(string Status, string? ReasonCode, string? ObservedThroughLsn, int ObservedSegments, int MissingSegments)
    {
        public bool RecoveryProven => false;
        public bool TemporalRecoveryProven => false;
    }

    public static Assessment Assess(string? systemIdentifier, int? pgMajor, long? timeline, string? startLsn, string? finishLsn, IReadOnlyList<WalHeader> headers)
    {
        if (!ulong.TryParse(systemIdentifier, NumberStyles.None, CultureInfo.InvariantCulture, out var system) || system == 0 ||
            system.ToString(CultureInfo.InvariantCulture) != systemIdentifier ||
            pgMajor is not (15 or 17 or 18) || timeline is null or < 1 or > uint.MaxValue ||
            !RemotePostgresWalCoverage.TryParseLsn(startLsn, out var start) ||
            !RemotePostgresWalCoverage.TryParseLsn(finishLsn, out var finish) || start == 0 || finish <= start)
            return new("insufficient_evidence", "base_identity_incomplete", null, 0, 0);
        if (headers.Count == 0) return new("insufficient_evidence", "wal_headers_missing", null, 0, 0);
        if (headers.Count > MaximumAssessedSegments) return new("unsupported", "wal_assessment_limit", null, headers.Count, 0);

        long? segmentBytes = null;
        var positions = new SortedSet<ulong>();
        foreach (var header in headers)
        {
            if (header is null) return new("invalid", "wal_header_missing", null, headers.Count, 0);
            if (header.SystemIdentifier != systemIdentifier || header.PgMajor != pgMajor || header.Timeline != timeline ||
                header.SegmentBytes is < 1024 * 1024 or > 1024 * 1024 * 1024 ||
                (header.SegmentBytes & (header.SegmentBytes - 1)) != 0 ||
                !RemotePostgresWalCoverage.TryParseLsn(header.PageAddressLsn, out var address) || address % (ulong)header.SegmentBytes != 0)
                return new("invalid", "wal_identity_mismatch", null, headers.Count, 0);
            segmentBytes ??= header.SegmentBytes;
            if (segmentBytes != header.SegmentBytes) return new("invalid", "wal_segment_size_mismatch", null, headers.Count, 0);
            if (!positions.Add(address)) return new("invalid", "wal_duplicate_position", null, headers.Count, 0);
        }

        var first = positions.Min;
        var last = positions.Max;
        var size = (ulong)segmentBytes!.Value;
        // Do not iterate over absent segments: two hostile far-apart LSNs must
        // not cause billions of iterations or a wrap-around at ulong.MaxValue.
        var span = (last - first) / size + 1;
        if (span > MaximumAssessedSegments)
            return new("unsupported", "wal_span_limit", null, headers.Count, 0);
        var missing = (int)span - positions.Count;
        if (missing > 0) return new("gap", "wal_sequence_gap", null, headers.Count, missing);

        // finish is exclusive; an exact segment boundary does not require the
        // next segment just to describe the declared backup interval.
        var startSegment = start / size * size;
        var finishSegment = (finish - 1) / size * size;
        if (first > startSegment || last < finishSegment)
            return new("insufficient_evidence", "base_wal_range_uncovered", null, headers.Count, 0);
        var lastByte = last > ulong.MaxValue - (size - 1) ? ulong.MaxValue : last + size - 1;
        var observedThrough = Math.Min(finish - 1, lastByte);
        return new("headers_contiguous", null, RemotePostgresWalCoverage.FormatLsn(observedThrough), headers.Count, 0);
    }
}
