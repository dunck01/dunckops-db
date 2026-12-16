using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Security;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Queries.Backups;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;
using DunckOps.Domain.Enums;

namespace DunckOps.Application.Queries.Metrics;

public record GetPitrTimelineQuery(Guid CompanyId, Guid UserId, Guid DatabaseId) : IRequest<GetPitrTimelineResultDto>;

public record GetPitrTimelineResultDto(
    List<PitrTimelineItemDto> Timeline,
    PitrTimelineWindowDto? Window = null,
    List<PitrTimelineEventDto>? Events = null,
    List<PitrTimelineGapDto>? Gaps = null
);

public record PitrTimelineItemDto(
    string Label,
    string Time,
    string Type
);

public record PitrTimelineWindowDto(
    string StartsAt,
    string EndsAt
);

public record PitrTimelineEventDto(
    string Id,
    string Label,
    string At,
    string Type
);

public record PitrTimelineGapDto(
    string Id,
    string StartsAt,
    string EndsAt,
    string Reason
);

public class GetPitrTimelineQueryHandler : IRequestHandler<GetPitrTimelineQuery, GetPitrTimelineResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly ISender _sender;

    public GetPitrTimelineQueryHandler(IApplicationDbContext context, IAuthorizationService authorizationService, ISender sender)
    {
        _context = context;
        _authorizationService = authorizationService;
        _sender = sender;
    }

    public async Task<GetPitrTimelineResultDto> Handle(GetPitrTimelineQuery request, CancellationToken cancellationToken)
    {
        var database = await _authorizationService.AssertDatabasePermissionAsync(request.CompanyId, request.UserId, request.DatabaseId, PermissionNames.PitrView, cancellationToken);

        if (database == null) throw new NotFoundException("Database not found or forbidden");

        if (database.Engine == DatabaseEngine.Cassandra)
        {
            var status = await _sender.Send(new GetPitrStatusQuery(request.CompanyId, request.UserId, request.DatabaseId), cancellationToken);
            var evidence = status.EngineProtection!;
            var items = new List<PitrTimelineItemDto>();
            var engineEvents = new List<PitrTimelineEventDto>();
            if (evidence.SnapshotId is { } snapshotId && evidence.SnapshotCompletedAtUtc is { } completed)
            {
                var label = LocalizedText.Select("Snapshot verificado", "Verified snapshot");
                items.Add(new(label, completed.ToString("o"), "backup"));
                engineEvents.Add(new(snapshotId.ToString(), label, completed.ToString("o"), "backup"));
            }
            if (evidence.CoverageEndUtc is { } end)
            {
                var label = LocalizedText.Select("Cobertura selada de commitlog", "Sealed commitlog coverage");
                items.Add(new(label, end.ToString("o"), "commitlog"));
                engineEvents.Add(new(evidence.CollectionId!.Value.ToString(), label, end.ToString("o"), "commitlog"));
            }
            return new(items, status.EarliestRestorableTime is { } start && status.LatestRestorableTime is { } finish
                ? new(start, finish) : null, engineEvents, new());
        }

        var isPostgres = database.Engine == DatabaseEngine.Postgresql;
        var logTerm = database.Engine switch
        {
            DatabaseEngine.Mysql or DatabaseEngine.Mariadb => "Binlog",
            DatabaseEngine.Mongodb => "Oplog",
        DatabaseEngine.Cassandra => "Commitlog",
            _ => "WAL"
        };

        var backups = await _context.Backups
            .AsNoTracking()
            .Where(b => b.CompanyId == request.CompanyId &&
                b.DatabaseInstanceId == request.DatabaseId &&
                b.Type == BackupType.Full &&
                b.Status == JobStatus.Completed &&
                b.IntegrityError == null &&
                (!isPostgres ||
                 (b.ManifestSha256 != null &&
                  b.ArtifactCount > 0 &&
                  b.Artifacts.Count(a =>
                      a.StorageConfigId == b.StorageConfigId &&
                      a.Sha256 != null &&
                      a.Sha256 != string.Empty) == b.ArtifactCount)))
            .OrderByDescending(b => b.CreatedAt)
            .Take(10)
            .ToListAsync(cancellationToken);

        var timeline = new List<PitrTimelineItemDto>();
        var events = new List<PitrTimelineEventDto>();
        var gapDtos = new List<PitrTimelineGapDto>();

        foreach (var backup in backups)
        {
            var backupAt = (backup.CompletedAt ?? backup.CreatedAt).ToString("o");
            timeline.Add(new PitrTimelineItemDto(
                $"Backup {backup.Type}",
                backupAt,
                "backup"
            ));
            events.Add(new PitrTimelineEventDto(
                backup.Id.ToString(),
                $"Backup {backup.Type}",
                backupAt,
                "backup"
            ));
        }

        var wals = await _context.WalArchiveArtifacts
            .AsNoTracking()
            .Where(artifact => artifact.CompanyId == request.CompanyId &&
                                artifact.DatabaseInstanceId == request.DatabaseId &&
                                artifact.StorageConfigId == database.StorageConfigId &&
                                artifact.SizeBytes > 0 &&
                               artifact.ChecksumVerifiedAt != null &&
                               !string.IsNullOrWhiteSpace(artifact.Sha256))
            .OrderByDescending(artifact => artifact.ObjectLastModifiedAt)
            .Take(10)
            .ToListAsync(cancellationToken);
        foreach (var wal in wals)
        {
            var walAt = wal.ObjectLastModifiedAt.ToString("o");
            var label = LocalizedText.Select($"{logTerm} confirmado", $"Confirmed {logTerm}");
            timeline.Add(new PitrTimelineItemDto(label, walAt, "wal"));
            if (backups.Count > 0)
            {
                events.Add(new PitrTimelineEventDto(
                    wal.Id.ToString(),
                    label,
                    walAt,
                    "wal"
                ));
            }
        }

        if (isPostgres)
        {
            var gaps = await _context.PitrGaps
                .AsNoTracking()
                .Where(gap => gap.CompanyId == request.CompanyId && gap.DatabaseInstanceId == request.DatabaseId)
                .OrderByDescending(gap => gap.EndAt)
                .ToListAsync(cancellationToken);
            foreach (var gap in gaps)
            {
                timeline.Add(new PitrTimelineItemDto(LocalizedText.Select("Lacuna PITR", "PITR gap"), gap.StartAt.ToString("o"), "gap"));
                gapDtos.Add(new PitrTimelineGapDto(
                    gap.Id.ToString(),
                    gap.StartAt.ToString("o"),
                    gap.EndAt.ToString("o"),
                    gap.Reason
                ));
            }
        }

        PitrTimelineWindowDto? window = null;
        if (isPostgres)
        {
            // Events describe observed artifacts, not a proven recovery window. Use
            // the same conservative decision as /pitr rather than deriving coverage
            // from upload timestamps or the absence of registered gaps.
            var status = await _sender.Send(new GetPitrStatusQuery(request.CompanyId, request.UserId, request.DatabaseId), cancellationToken);
            if (status.EarliestRestorableTime != null && status.LatestRestorableTime != null)
            {
                window = new PitrTimelineWindowDto(status.EarliestRestorableTime, status.LatestRestorableTime);
            }
        }

        return new GetPitrTimelineResultDto(
            timeline.OrderBy(item => item.Time).ToList(),
            window,
            events.OrderBy(item => item.At).ToList(),
            gapDtos);
    }
}
