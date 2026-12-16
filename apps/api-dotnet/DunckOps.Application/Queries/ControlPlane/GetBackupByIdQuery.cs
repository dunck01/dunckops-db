using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;
using DunckOps.Application.DTOs;

namespace DunckOps.Application.Queries.ControlPlane;

public record GetBackupByIdQuery(Guid CompanyId, Guid UserId, Guid BackupId) : IRequest<BackupDetailsDto?>;

public record BackupDetailsDto(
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
    DatabaseSummaryDto Database, 
    StorageConfigSummaryDto? StorageConfig,
    string? ManifestSha256,
    int? ArtifactCount,
    DateTime? IntegrityVerifiedAt,
    DateTime? IntegrityCheckedAt,
    string? IntegrityError,
    DateTime? ReplicaVerifiedAt,
    string? ReplicationError
);

public record DatabaseSummaryDto(Guid Id, string Name);

public class GetBackupByIdQueryHandler : IRequestHandler<GetBackupByIdQuery, BackupDetailsDto?>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;

    public GetBackupByIdQueryHandler(IApplicationDbContext context, IAuthorizationService authorizationService)
    {
        _context = context;
        _authorizationService = authorizationService;
    }

    public async Task<BackupDetailsDto?> Handle(GetBackupByIdQuery request, CancellationToken cancellationToken)
    {
        var backup = await _context.Backups
            .AsNoTracking()
            .Include(b => b.DatabaseInstance)
            .Include(b => b.StorageConfig)
            .FirstOrDefaultAsync(b => b.Id == request.BackupId && b.CompanyId == request.CompanyId, cancellationToken);

        if (backup == null) return null;

        var databaseAccess = await _authorizationService.AssertDatabasePermissionAsync(request.CompanyId, request.UserId, backup.DatabaseInstanceId, "view_backups", cancellationToken);
        if (databaseAccess == null) return null;

        var artifacts = await _context.BackupArtifacts
            .AsNoTracking()
            .Where(a => a.BackupId == backup.Id)
            .ToListAsync(cancellationToken);

        return new BackupDetailsDto(
            backup.Id, 
            backup.DatabaseInstanceId, 
            backup.StorageConfigId,
            backup.BackupName, 
            backup.Type.ToString().ToLower(), 
            backup.WalFileName,
            backup.StoragePath,
            backup.SizeBytes,
            backup.Status.ToString().ToLower(), 
            backup.StartedAt,
            backup.CompletedAt,
            backup.CreatedAt,
            new DatabaseSummaryDto(backup.DatabaseInstance.Id, backup.DatabaseInstance.Name),
            backup.StorageConfig != null ? new StorageConfigSummaryDto(backup.StorageConfig.Id, backup.StorageConfig.Name, backup.StorageConfig.Provider.ToString().ToLower(), backup.StorageConfig.Status.ToString().ToLower()) : null,
            backup.ManifestSha256,
            backup.ArtifactCount,
            backup.IntegrityVerifiedAt,
            backup.IntegrityCheckedAt,
            backup.IntegrityError,
            backup.StorageConfig?.ReplicationStorageConfigId is Guid replicaStorageId &&
                artifacts.Count > 0 &&
                artifacts.All(a => a.ReplicaStorageConfigId == replicaStorageId && a.ReplicaVerifiedAt >= DateTime.UtcNow.AddDays(-7))
                    ? artifacts.Min(a => a.ReplicaVerifiedAt)
                    : null,
            artifacts.FirstOrDefault(a => a.ReplicationError != null)?.ReplicationError
        );
    }
}
