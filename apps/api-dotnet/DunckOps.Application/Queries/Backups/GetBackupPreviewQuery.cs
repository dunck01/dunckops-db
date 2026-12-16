using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Security;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Interfaces.Adapters;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.Backups;

public record GetBackupPreviewQuery(Guid CompanyId, Guid UserId, Guid DatabaseInstanceId) : IRequest<GetBackupPreviewResultDto>;

public record GetBackupPreviewResultDto(
    BackupPreviewDetailDto Preview
);

public record BackupPreviewDetailDto(
    string Command,
    string? Recovery,
    string? ExecutionMode,
    string? SourceContainer,
    string? PgDataPath,
    string? StorageProvider,
    string? StorageBucket,
    string? StoragePrefix
);

public class GetBackupPreviewQueryHandler : IRequestHandler<GetBackupPreviewQuery, GetBackupPreviewResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IControlPlaneOrchestrator _orchestrator;
    private readonly IEngineAdapterRegistry _engineAdapterRegistry;
    private readonly Microsoft.Extensions.Configuration.IConfiguration _configuration;
    private readonly IEncryptionService _encryptionService;

    public GetBackupPreviewQueryHandler(
        IApplicationDbContext context, 
        IAuthorizationService authorizationService, 
        IControlPlaneOrchestrator orchestrator, 
        IEngineAdapterRegistry engineAdapterRegistry,
        Microsoft.Extensions.Configuration.IConfiguration configuration,
        IEncryptionService encryptionService)
    {
        _context = context;
        _authorizationService = authorizationService;
        _orchestrator = orchestrator;
        _engineAdapterRegistry = engineAdapterRegistry;
        _configuration = configuration;
        _encryptionService = encryptionService;
    }

    public async Task<GetBackupPreviewResultDto> Handle(GetBackupPreviewQuery request, CancellationToken cancellationToken)
    {
        var database = await _authorizationService.AssertDatabasePermissionAsync(request.CompanyId, request.UserId, request.DatabaseInstanceId, PermissionNames.BackupTrigger, cancellationToken);

        if (database == null) throw new NotFoundException("Database not found or forbidden");

        var loadedDatabase = await _context.DatabaseInstances
            .Include(d => d.Server)
            .Include(d => d.StorageConfig)
            .FirstOrDefaultAsync(d => d.Id == database.Id && d.CompanyId == request.CompanyId, cancellationToken);

        database = loadedDatabase ?? database;

        if (database.StorageConfig is null)
        {
            database.StorageConfig = await _context.StorageConfigs
                .AsNoTracking()
                .Where(s => s.CompanyId == database.CompanyId && s.ProjectId == database.ProjectId)
                .OrderByDescending(s => s.LastTestedAt.HasValue)
                .ThenByDescending(s => s.LastTestedAt)
                .ThenByDescending(s => s.CreatedAt)
                .FirstOrDefaultAsync(cancellationToken);

            if (database.StorageConfig is null && DunckOps.Application.Common.Helpers.StorageFallbackHelper.IsLocalEnvironmentEnabled(_configuration))
            {
                database.StorageConfig = DunckOps.Application.Common.Helpers.StorageFallbackHelper.GetLocalMinioFallback(
                    database.CompanyId,
                    database.ProjectId,
                    database.Name,
                    _configuration,
                    _encryptionService);
            }
        }

        var capabilities = await _engineAdapterRegistry.GetAdapter(database.Engine).DetectCapabilitiesAsync(database, cancellationToken);
        if (!capabilities.SupportsPhysicalBackup && !capabilities.SupportsLogicalBackup)
        {
            throw new NotSupportedException("Backups are not supported for this database engine.");
        }

        var result = await _orchestrator.GetBackupPreviewAsync(database, cancellationToken);

        if (!result.Success)
        {
            throw new BusinessException(result.Error ?? "Failed to generate backup preview");
        }

        return new GetBackupPreviewResultDto(new BackupPreviewDetailDto(
            result.Command ?? "",
            result.Recovery,
            result.ExecutionMode,
            result.SourceContainer,
            result.PgDataPath,
            result.StorageProvider,
            result.StorageBucket,
            result.StoragePrefix
        ));
    }
}
