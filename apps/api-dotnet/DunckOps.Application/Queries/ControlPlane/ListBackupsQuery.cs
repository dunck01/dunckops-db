using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Models;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.ControlPlane;

public record ListBackupsQuery(Guid CompanyId, Guid UserId, Guid DatabaseId, int PageNumber = 1, int PageSize = 10) : IRequest<PagedResult<BackupDto>?>;

public record BackupDto(
    Guid Id, 
    Guid DatabaseInstanceId, 
    Guid? StorageConfigId,
    string BackupName, 
    string Type, 
    string? WalFileName,
    string? StoragePath,
    long? SizeBytes,
    string Status, 
    DateTime? StartedAt,
    DateTime? CompletedAt,
    DateTime CreatedAt,
    string IntegrityState,
    int? ArtifactCount,
    DateTime? IntegrityVerifiedAt,
    DateTime? IntegrityCheckedAt,
    string? IntegrityError,
    DateTime? ReplicaVerifiedAt,
    string? ReplicationError
);

public class ListBackupsQueryHandler : IRequestHandler<ListBackupsQuery, PagedResult<BackupDto>?>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;

    public ListBackupsQueryHandler(IApplicationDbContext context, IAuthorizationService authorizationService)
    {
        _context = context;
        _authorizationService = authorizationService;
    }

    public async Task<PagedResult<BackupDto>?> Handle(ListBackupsQuery request, CancellationToken cancellationToken)
    {
        var database = await _authorizationService.AssertDatabasePermissionAsync(request.CompanyId, request.UserId, request.DatabaseId, "view_backups", cancellationToken);
        if (database == null) return null; // NotFound/Forbidden

        var query = _context.Backups
            .AsNoTracking()
            .Where(b => b.DatabaseInstanceId == request.DatabaseId && b.CompanyId == request.CompanyId);

        var totalCount = await query.CountAsync(cancellationToken);

        var backups = await query
            .OrderByDescending(b => b.CreatedAt)
            .Skip((request.PageNumber - 1) * request.PageSize)
            .Take(request.PageSize)
            .ToListAsync(cancellationToken);
        var backupIds = backups.Select(b => b.Id).ToList();
        var storageIds = backups.Where(b => b.StorageConfigId.HasValue).Select(b => b.StorageConfigId!.Value).Distinct().ToList();
        var replicaTargets = await _context.StorageConfigs
            .AsNoTracking()
            .Where(s => storageIds.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, s => s.ReplicationStorageConfigId, cancellationToken);
        var artifactEvidence = await _context.BackupArtifacts
            .AsNoTracking()
            .Where(a => backupIds.Contains(a.BackupId))
            .ToListAsync(cancellationToken);
        var replicaCutoff = DateTime.UtcNow.AddDays(-7);
        var integrityCutoff = DateTime.UtcNow.AddHours(-24);

        var items = backups.Select(b =>
        {
            var artifacts = artifactEvidence.Where(a => a.BackupId == b.Id).ToList();
            var expectedReplicaId = b.StorageConfigId.HasValue && replicaTargets.TryGetValue(b.StorageConfigId.Value, out var target)
                ? target
                : null;
            var replicaVerifiedAt = expectedReplicaId.HasValue && artifacts.Count > 0 && artifacts.All(a =>
                a.ReplicaStorageConfigId == expectedReplicaId && a.ReplicaVerifiedAt >= replicaCutoff)
                ? artifacts.Min(a => a.ReplicaVerifiedAt)
                : null;
            var isPostgres = database.Engine == Domain.Enums.DatabaseEngine.Postgresql;
            // Legacy non-PostgreSQL records may contain synthesized metadata,
            // including verification timestamps. They are not payload evidence.
            var catalogComplete = isPostgres && b.ArtifactCount > 0 && artifacts.Count == b.ArtifactCount;
            var lastIntegrityCheck = b.IntegrityCheckedAt ?? b.IntegrityVerifiedAt ?? b.VerifiedAt ?? b.CompletedAt;
            var integrityState = b.IntegrityError != null ? "failed" :
                (isPostgres && (b.IntegrityVerifiedAt == null || b.ManifestSha256 == null || !catalogComplete)) || (!isPostgres && !catalogComplete) ? "unknown" :
                lastIntegrityCheck < integrityCutoff ? "stale" : "valid";
            return new BackupDto(
            b.Id, 
            b.DatabaseInstanceId, 
            b.StorageConfigId,
            b.BackupName, 
            b.Type.ToString().ToLower(), 
            b.WalFileName,
            b.StoragePath,
            b.SizeBytes,
            b.Status.ToString().ToLower(), 
            b.StartedAt,
            b.CompletedAt,
            b.CreatedAt,
            integrityState,
            b.ArtifactCount,
            b.IntegrityVerifiedAt,
            b.IntegrityCheckedAt,
            b.IntegrityError,
            replicaVerifiedAt,
            artifacts.FirstOrDefault(a => a.ReplicationError != null)?.ReplicationError
        );
        }).ToList();

        return new PagedResult<BackupDto>(items, totalCount, request.PageNumber, request.PageSize);
    }
}
