using System.Globalization;
using DunckOps.Application.Interfaces;
using DunckOps.Domain;
using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Common;

// Recovery window of a PostgreSQL base backup, proven from native evidence instead of object dates:
// the base start/finish LSN and timeline read from the WAL-G metadata + stop sentinel, and an unbroken
// sequence of checksum-verified archived WAL segments on that timeline from the base start segment.
// The upper bound is the archive time of the last contiguous segment minus the push latency margin.
// PostgreSQL itself enforces the target during replay: recovery that cannot reach recovery_target_time
// ends with FATAL and the destination is never promoted, so an optimistic bound cannot yield a wrong copy.
public static class PostgresPitrCoverage
{
    // A segment archived at M holds every record written before its switch (~M minus the push latency);
    // archive_timeout bounds RPO, not this proof, so the margin only absorbs the push latency.
    public const int ArchiveLatencyMarginSeconds = 60;

    public sealed record Window(Guid BackupId, DateTime BaseCompletedAtUtc, DateTime LatestRecoverableUtc, string LastSegment);

    public static async Task<(Window? Window, string ReasonCode)> ForBackupAsync(IApplicationDbContext context, Guid companyId,
        DatabaseInstance database, Guid backupId, DateTime baseCompletedAtUtc, CancellationToken ct)
    {
        if (context is not IPostgresEvidenceDbContext evidenceContext) return (null, "base_evidence_missing");
        var evidence = await evidenceContext.PostgresBackupEvidence.AsNoTracking()
            .Where(e => e.CompanyId == companyId && e.DatabaseInstanceId == database.Id && e.BackupId == backupId &&
                e.StorageConfigId == database.StorageConfigId && e.IsActive && e.State == "metadata_observed")
            .Select(e => new { e.Timeline, e.StartLsn, e.FinishLsn })
            .SingleOrDefaultAsync(ct);
        if (evidence is null || evidence.Timeline is not { } timeline || timeline < 1 || timeline > uint.MaxValue ||
            !RemotePostgresWalCoverage.TryParseLsn(evidence.StartLsn, out var start) ||
            !RemotePostgresWalCoverage.TryParseLsn(evidence.FinishLsn, out var finish) || start == 0 || finish <= start)
            return (null, "base_evidence_missing");

        var size = (ulong)WalSegmentSequence.DefaultWalSegmentSizeBytes;
        var startSegment = start / size;
        var finishSegment = (finish - 1) / size;
        // Segment identity comes from the canonical object name (compression suffix stripped), never from a
        // cached column; only checksum-verified objects of the base timeline count.
        var rows = await context.WalArchiveArtifacts.AsNoTracking()
            .Where(a => a.CompanyId == companyId && a.DatabaseInstanceId == database.Id && a.StorageConfigId == database.StorageConfigId &&
                a.IsActive && a.SizeBytes > 0 && a.ChecksumVerifiedAt != null && a.Sha256 != null && a.Sha256 != string.Empty)
            .Select(a => new { a.ObjectKey, a.ObjectLastModifiedAt })
            .ToListAsync(ct);

        var segments = new Dictionary<ulong, DateTime>();
        foreach (var row in rows)
        {
            if (!WalSegmentSequence.TryParseObjectKey(row.ObjectKey, out var rowTimeline, out var index, out _) ||
                rowTimeline != (uint)timeline || index < startSegment)
                continue;
            // The same segment stored twice (re-archive) keeps the latest observation.
            segments[index] = segments.TryGetValue(index, out var seen) && seen > row.ObjectLastModifiedAt ? seen : row.ObjectLastModifiedAt;
        }

        var last = startSegment;
        if (!segments.ContainsKey(startSegment)) return (null, "base_wal_range_uncovered");
        while (segments.ContainsKey(last + 1)) last++;
        if (last < finishSegment) return (null, "base_wal_range_uncovered");

        var archivedThrough = segments[last];
        var latest = archivedThrough.AddSeconds(-ArchiveLatencyMarginSeconds);
        latest = new DateTime(latest.Ticks - latest.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
        if (latest <= baseCompletedAtUtc) return (null, "pitr_window_pending");
        return (new Window(backupId, baseCompletedAtUtc, latest, WalSegmentSequence.FormatFileName((uint)timeline, last)), "covered");
    }
}
