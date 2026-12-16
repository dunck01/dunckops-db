using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.ControlPlane;

public record ReplicationHealthDto(
    bool Configured,
    string? PrimaryStorageName,
    string? ReplicaStorageName,
    DateTime? LastReplicaVerifiedAt,
    int? LagSeconds,
    int PendingArtifactCount,
    int FailedArtifactCount,
    string State,
    string? LatestError
);

public record GetReplicationHealthQuery(Guid CompanyId, Guid UserId, Guid DatabaseId) : IRequest<ReplicationHealthDto>;

public class GetReplicationHealthQueryHandler : IRequestHandler<GetReplicationHealthQuery, ReplicationHealthDto>
{
    private static readonly TimeSpan StaleThreshold = TimeSpan.FromMinutes(20);
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;

    public GetReplicationHealthQueryHandler(IApplicationDbContext context, IAuthorizationService authorizationService)
    {
        _context = context;
        _authorizationService = authorizationService;
    }

    public async Task<ReplicationHealthDto> Handle(GetReplicationHealthQuery request, CancellationToken cancellationToken)
    {
        var database = await _authorizationService.AssertDatabasePermissionAsync(
            request.CompanyId,
            request.UserId,
            request.DatabaseId,
            "view_backups",
            cancellationToken);
        if (database == null)
        {
            throw new NotFoundException("Banco de dados não encontrado ou sem permissão.", "database.not_found");
        }

        if (!database.StorageConfigId.HasValue)
        {
            return new ReplicationHealthDto(false, null, null, null, null, 0, 0, "not_configured", null);
        }

        var primaryStorage = await _context.StorageConfigs
            .AsNoTracking()
            .Where(storage => storage.Id == database.StorageConfigId.Value && storage.CompanyId == request.CompanyId)
            .Select(storage => new { storage.Id, storage.Name, storage.ReplicationStorageConfigId })
            .FirstOrDefaultAsync(cancellationToken);
        if (primaryStorage?.ReplicationStorageConfigId is not Guid replicaStorageId)
        {
            return new ReplicationHealthDto(false, primaryStorage?.Name, null, null, null, 0, 0, "not_configured", null);
        }

        var replicaStorageName = await _context.StorageConfigs
            .AsNoTracking()
            .Where(storage => storage.Id == replicaStorageId && storage.CompanyId == request.CompanyId)
            .Select(storage => storage.Name)
            .FirstOrDefaultAsync(cancellationToken);

        var walArtifacts = await _context.WalArchiveArtifacts
            .AsNoTracking()
            .Where(artifact => artifact.CompanyId == request.CompanyId &&
                               artifact.DatabaseInstanceId == request.DatabaseId &&
                               artifact.StorageConfigId == primaryStorage!.Id)
            .Select(artifact => new ReplicationEvidence(
                artifact.ObjectLastModifiedAt,
                artifact.ReplicaStorageConfigId,
                artifact.ReplicaVerifiedAt,
                artifact.ReplicationError))
            .ToListAsync(cancellationToken);
        var backupArtifacts = await _context.BackupArtifacts
            .AsNoTracking()
            .Where(artifact => artifact.CompanyId == request.CompanyId &&
                               artifact.Backup.DatabaseInstanceId == request.DatabaseId &&
                               artifact.StorageConfigId == primaryStorage.Id)
            .Select(artifact => new ReplicationEvidence(
                artifact.ChecksumVerifiedAt,
                artifact.ReplicaStorageConfigId,
                artifact.ReplicaVerifiedAt,
                artifact.ReplicationError))
            .ToListAsync(cancellationToken);
        var evidence = walArtifacts.Concat(backupArtifacts).ToList();
        var failed = evidence.Where(item => !string.IsNullOrWhiteSpace(item.ReplicationError)).ToList();
        var pendingCount = evidence.Count(item => string.IsNullOrWhiteSpace(item.ReplicationError) &&
            (item.ReplicaStorageConfigId != replicaStorageId || !item.ReplicaVerifiedAt.HasValue));
        DateTime? lastReplicaVerifiedAt = evidence
            .Where(item => string.IsNullOrWhiteSpace(item.ReplicationError) &&
                           item.ReplicaStorageConfigId == replicaStorageId &&
                           item.ReplicaVerifiedAt.HasValue)
            .Select(item => item.ReplicaVerifiedAt)
            .Max();
        var latestSourceEvidenceAt = evidence.Select(item => item.SourceObservedAt).DefaultIfEmpty().Max();
        var now = DateTime.UtcNow;
        int? lagSeconds = latestSourceEvidenceAt == default
            ? null
            : lastReplicaVerifiedAt.HasValue
                ? Math.Max(0, (int)(latestSourceEvidenceAt - lastReplicaVerifiedAt.Value).TotalSeconds)
                : Math.Max(0, (int)(now - latestSourceEvidenceAt).TotalSeconds);
        var state = failed.Count > 0 || lagSeconds >= StaleThreshold.TotalSeconds
            ? "critical"
            : pendingCount > 0 || !lastReplicaVerifiedAt.HasValue
                ? "warning"
                : "healthy";

        return new ReplicationHealthDto(
            true,
            primaryStorage.Name,
            replicaStorageName,
            lastReplicaVerifiedAt,
            lagSeconds,
            pendingCount,
            failed.Count,
            state,
            failed.FirstOrDefault()?.ReplicationError);
    }

    private record ReplicationEvidence(DateTime SourceObservedAt, Guid? ReplicaStorageConfigId, DateTime? ReplicaVerifiedAt, string? ReplicationError);
}
