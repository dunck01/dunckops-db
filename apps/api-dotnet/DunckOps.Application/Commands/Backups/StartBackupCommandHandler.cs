using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Interfaces.Adapters;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.Backups;

public class StartBackupCommandHandler : IRequestHandler<StartBackupCommand, string>
{
    private readonly IApplicationDbContext _context;
    private readonly IBackgroundJobService _backgroundJobService;
    private readonly IAuthorizationService _authorizationService;
    private readonly IEngineAdapterRegistry _engineAdapterRegistry;
    
    public StartBackupCommandHandler(
        IApplicationDbContext context,
        IBackgroundJobService backgroundJobService, 
        IAuthorizationService authorizationService, 
        IEngineAdapterRegistry engineAdapterRegistry)
    {
        _context = context;
        _backgroundJobService = backgroundJobService;
        _authorizationService = authorizationService;
        _engineAdapterRegistry = engineAdapterRegistry;
    }

    public async Task<string> Handle(StartBackupCommand request, CancellationToken cancellationToken)
    {
        var database = await _authorizationService.AssertDatabasePermissionAsync(request.CompanyId, request.UserId, request.DatabaseInstanceId, "backup", cancellationToken);

        if (database == null) throw new NotFoundException("Database not found or forbidden");

        if (await DunckOps.Application.Common.Helpers.ManagedClusterDatabase.FindHostAsync(_context, database, cancellationToken) is { } clusterHost)
            throw DunckOps.Application.Common.Helpers.ManagedClusterDatabase.BackupRefused(clusterHost);

        var capabilities = await _engineAdapterRegistry.GetAdapter(database.Engine).DetectCapabilitiesAsync(database, cancellationToken);
        var backupType = string.IsNullOrWhiteSpace(request.BackupType) ? "full" : request.BackupType;
        
        var isExplicitPhysical = backupType.Equals("physical", StringComparison.OrdinalIgnoreCase);
        var isExplicitLogical = backupType.Equals("logical", StringComparison.OrdinalIgnoreCase);

        if (isExplicitPhysical && !capabilities.SupportsPhysicalBackup)
        {
            throw new NotSupportedException("Physical backups are not supported for this database engine.");
        }

        if (isExplicitLogical && !capabilities.SupportsLogicalBackup)
        {
            throw new NotSupportedException("Logical backups are not supported for this database engine.");
        }

        if (!capabilities.SupportsPhysicalBackup && !capabilities.SupportsLogicalBackup)
        {
            throw new NotSupportedException("Backups are not supported for this database engine.");
        }

        var domainBackupType = backupType.Equals("wal", StringComparison.OrdinalIgnoreCase) 
            ? BackupType.Wal 
            : BackupType.Full;
        var storageConfigId = database.StorageConfigId ?? await _context.StorageConfigs
            .AsNoTracking()
            .Where(s => s.CompanyId == request.CompanyId && s.ProjectId == database.ProjectId)
            .OrderByDescending(s => s.LastTestedAt.HasValue)
            .ThenByDescending(s => s.LastTestedAt)
            .ThenByDescending(s => s.CreatedAt)
            .Select(s => (Guid?)s.Id)
            .FirstOrDefaultAsync(cancellationToken);

        var backup = new Backup
        {
            CompanyId = request.CompanyId,
            DatabaseInstanceId = request.DatabaseInstanceId,
            StorageConfigId = storageConfigId,
            BackupName = $"ManualBackup_{DateTime.UtcNow:yyyyMMddHHmmss}",
            Type = domainBackupType,
            Status = JobStatus.Pending,
            UserId = request.UserId,
            CorrelationId = Guid.NewGuid(),
            EncryptionSecretId = database.BackupEncryptionSecretId
        };

        _context.Backups.Add(backup);
        await _context.SaveChangesAsync(cancellationToken);

        _backgroundJobService.EnqueueBackupJob(backup.Id.ToString(), backupType);
        
        return backup.Id.ToString();
    }
}
