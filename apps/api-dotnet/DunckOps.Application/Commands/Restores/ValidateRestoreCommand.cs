using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Interfaces.Adapters;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using MediatR;

namespace DunckOps.Application.Commands.Restores;

public record ValidateRestoreCommand(
    Guid CompanyId,
    Guid UserId,
    Guid DatabaseId,
    string? RestorePoint
) : IRequest<ValidateRestoreResultDto>;

public record ValidateRestoreResultDto(
    RestoreJobDto RestoreJob
);

public record RestoreJobDto(
    Guid Id,
    Guid SourceDatabaseId,
    DateTime RestorePoint,
    string Status,
    bool IsValidation,
    DateTime CreatedAt
);

public class ValidateRestoreCommandHandler : IRequestHandler<ValidateRestoreCommand, ValidateRestoreResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IEngineAdapterRegistry _engineAdapterRegistry;
    private readonly IBackgroundJobService _backgroundJobService;

    public ValidateRestoreCommandHandler(IApplicationDbContext context, IAuthorizationService authorizationService, IEngineAdapterRegistry engineAdapterRegistry, IBackgroundJobService backgroundJobService)
    {
        _context = context;
        _authorizationService = authorizationService;
        _engineAdapterRegistry = engineAdapterRegistry;
        _backgroundJobService = backgroundJobService;
    }

    public async Task<ValidateRestoreResultDto> Handle(ValidateRestoreCommand request, CancellationToken cancellationToken)
    {
        var database = await _authorizationService.AssertDatabasePermissionAsync(request.CompanyId, request.UserId, request.DatabaseId, "restore", cancellationToken);

        if (database == null) throw new NotFoundException("Database not found or forbidden");
        // Native engines are verified by snapshot + fingerprint (native protection), never by this PostgreSQL clone drill.
        if (database.Engine is DatabaseEngine.Mysql or DatabaseEngine.Mariadb or DatabaseEngine.Mongodb or DatabaseEngine.Cassandra)
            throw new DunckOps.Domain.Exceptions.BusinessException(DunckOps.Application.Common.Helpers.LocalizedText.Select(
                "Este banco é verificado pela proteção nativa (snapshot + fingerprint). Use \"Verificar agora\" no card de snapshots.",
                "This database is verified by native protection (snapshot + fingerprint). Use \"Verify now\" on the snapshots card."),
                "restore_validation.native_engine");


        var capabilities = await _engineAdapterRegistry.GetAdapter(database.Engine).DetectCapabilitiesAsync(database, cancellationToken);
        if (!capabilities.SupportsCloneRestore && !capabilities.SupportsPitr)
        {
            throw new NotSupportedException("Restore validation is not supported for this database engine.");
        }

        var requestedRestorePoint = ParseRestorePointOrCurrent(request.RestorePoint);

        var prerequisitePlan = await RestorePrerequisiteGuard.EnsureBackupChainReadyOrSeedInitialBackupAsync(
            _context,
            database,
            request.CompanyId,
            request.UserId,
            request.RestorePoint,
            seedInitialBackupWhenMissing: true,
            cancellationToken);

        var useLatestAvailableWal = IsLatestRestorePoint(request.RestorePoint);
        var restorePoint = prerequisitePlan.ShouldRunRestoreAfterInitialBackup
            ? DateTime.UtcNow
            : requestedRestorePoint;

        var job = new RestoreJob
        {
            CompanyId = request.CompanyId,
            SourceDatabaseId = request.DatabaseId,
            SourceBackupId = prerequisitePlan.SourceBackupId,
            RestorePoint = restorePoint,
            Status = JobStatus.Pending,
            IsValidation = true,
            IsClone = false,
            TargetDataDirectory = useLatestAvailableWal ? CreateRestoreJobCommandHandler.LatestBackupTargetMarker : null,
            UserId = request.UserId,
            RequestedBy = request.UserId.ToString()
        };

        _context.RestoreJobs.Add(job);
        await _context.SaveChangesAsync(cancellationToken);

        if (prerequisitePlan.InitialBackupId.HasValue)
        {
            _backgroundJobService.EnqueueRestoreAfterBackupJob(prerequisitePlan.InitialBackupId.Value.ToString(), "full", job.Id.ToString());
        }
        else
        {
            _backgroundJobService.EnqueueRestoreJob(job.Id.ToString());
        }

        var dto = new RestoreJobDto(
            job.Id,
            job.SourceDatabaseId,
            job.RestorePoint,
            job.Status.ToString().ToLower(),
            job.IsValidation,
            job.CreatedAt
        );

        return new ValidateRestoreResultDto(dto);
    }

    private static DateTime ParseRestorePointOrCurrent(string? restorePoint)
    {
        if (string.IsNullOrWhiteSpace(restorePoint) ||
            restorePoint.Equals("latest", StringComparison.OrdinalIgnoreCase) ||
            restorePoint.Equals("current", StringComparison.OrdinalIgnoreCase))
        {
            return DateTime.UtcNow;
        }

        if (!DateTime.TryParse(restorePoint, out var parsedRestorePoint))
        {
            throw new ArgumentException("Invalid restore point date format.");
        }

        return parsedRestorePoint.ToUniversalTime();
    }

    private static bool IsLatestRestorePoint(string? restorePoint)
    {
        return string.IsNullOrWhiteSpace(restorePoint) ||
               restorePoint.Equals("latest", StringComparison.OrdinalIgnoreCase) ||
               restorePoint.Equals("current", StringComparison.OrdinalIgnoreCase);
    }
}
