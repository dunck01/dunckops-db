using DunckOps.Application.Common.Helpers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Commands.Restores;
using DunckOps.Application.Common.Security;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.Jobs;

public record ListJobsQuery(Guid CompanyId, Guid UserId, string? Type = null, string? Status = null) : IRequest<JobsListDto>;

public record JobsListDto(List<JobListItemDto> Jobs);

public record JobListItemDto(string Type, JobDetailDto Job);

public record JobLogEventDto(
    Guid Id,
    string LogLevel,
    string Message,
    string? MetadataJson,
    DateTime CreatedAt
);

public record JobDetailDto(
    Guid Id,
    string Status,
    DateTime CreatedAt,
    DateTime? StartedAt,
    DateTime? CompletedAt,
    int? DurationMs,
    string? ErrorMessage,
    int Attempts,
    object? DatabaseInstance,
    object? SourceDatabase,
    object? TargetDatabase,
    string? BackupName,
    DateTime? RestorePoint,
    string ExecutionMode,
    string? PayloadJson = null,
    string? ResultJson = null,
    string? QueueName = null,
    List<JobLogEventDto>? LogEvents = null,
    bool IsControllable = false
);

public class ListJobsQueryHandler : IRequestHandler<ListJobsQuery, JobsListDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;

    public ListJobsQueryHandler(IApplicationDbContext context, IAuthorizationService authorizationService)
    {
        _context = context;
        _authorizationService = authorizationService;
    }

    public async Task<JobsListDto> Handle(ListJobsQuery request, CancellationToken cancellationToken)
    {
        var accessibleBackupDatabaseIds = await _authorizationService.GetAccessibleDatabaseIdsForPermissionAsync(
            request.CompanyId, request.UserId, PermissionNames.ViewBackups, cancellationToken);
        var accessibleRestoreDatabaseIds = await _authorizationService.GetAccessibleDatabaseIdsForPermissionAsync(
            request.CompanyId, request.UserId, PermissionNames.ViewPitr, cancellationToken);
        var accessibleDatabaseIds = await _authorizationService.GetAccessibleDatabaseIdsForPermissionAsync(
            request.CompanyId, request.UserId, PermissionNames.DatabaseView, cancellationToken);
        var isAdmin = await _authorizationService.HasRoleAtLeastAsync(
            request.CompanyId, request.UserId, "admin", cancellationToken);

        var backupsQuery = _context.Backups
            .AsNoTracking()
            .Include(b => b.DatabaseInstance)
            .Where(b => b.CompanyId == request.CompanyId);
        if (accessibleBackupDatabaseIds != null)
        {
            backupsQuery = backupsQuery.Where(b => accessibleBackupDatabaseIds.Contains(b.DatabaseInstanceId));
        }
        var backups = await backupsQuery.ToListAsync(cancellationToken);

        var restoreJobsQuery = _context.RestoreJobs
            .AsNoTracking()
            .Include(r => r.SourceDatabase)
            .Include(r => r.TargetDatabase)
            .Where(r => r.CompanyId == request.CompanyId);
        if (accessibleRestoreDatabaseIds != null)
        {
            restoreJobsQuery = restoreJobsQuery.Where(r => accessibleRestoreDatabaseIds.Contains(r.SourceDatabaseId));
        }
        var restoreJobs = await restoreJobsQuery.ToListAsync(cancellationToken);

        var genericJobs = (await _context.JobExecutions
            .AsNoTracking()
            .Where(j => j.CompanyId == request.CompanyId && isAdmin)
            .ToListAsync(cancellationToken))
            .Where(j => !EngineJobRelations.IsOrphan(j.Type, j.ProjectId))
            .ToList();
        var operationDatabases = await EngineJobRelations.OperationDatabasesAsync(_context, request.CompanyId,
            genericJobs.Where(j => j.Type == "engine_operation").Select(j => j.Id).ToList(), cancellationToken);
        var relations = genericJobs.ToDictionary(j => j.Id, j =>
        {
            var ids = EngineJobRelations.Ids(j.PayloadJson, j.ResultJson);
            return ids.Database is null && operationDatabases.TryGetValue(j.Id, out var operationDatabase) ? (operationDatabase, ids.Destination) : ids;
        });
        var relatedIds = relations.Values.SelectMany(r => new[] { r.Database, r.Destination }).Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList();
        var relatedNames = await _context.DatabaseInstances.AsNoTracking()
            .Where(d => d.CompanyId == request.CompanyId && relatedIds.Contains(d.Id))
            .Select(d => new { d.Id, d.Name, d.Host, d.Port, d.DatabaseName })
                .ToDictionaryAsync(d => d.Id, cancellationToken);

        var jobs = new List<JobListItemDto>();

        foreach (var backup in backups)
        {
            jobs.Add(new JobListItemDto(
                "backup",
                new JobDetailDto(
                    backup.Id,
                    backup.Status.ToString().ToLower(),
                    backup.CreatedAt,
                    backup.StartedAt,
                    backup.CompletedAt,
                    backup.DurationMs,
                    backup.ErrorMessage,
                    backup.Attempts,
                    backup.DatabaseInstance != null ? new { backup.DatabaseInstance.Id, backup.DatabaseInstance.Name } : null,
                    null,
                    null,
                    backup.BackupName,
                    null,
                    backup.DatabaseInstance?.ServerId is null ? "managed_runtime" : "ssh",
                    null,
                    null,
                    "default",
                    null
                )
            ));
        }

        foreach (var restore in restoreJobs)
        {
            var branchOptions = ParseBranchRestoreOptions(restore.SourceDataDirectory);
            var isDatabaseImport = string.Equals(branchOptions.SourceMode, "connection_import", StringComparison.OrdinalIgnoreCase);
            var isCleanProvision = string.Equals(branchOptions.SourceMode, "provision_clean", StringComparison.OrdinalIgnoreCase);
            var canViewTargetDatabase = restore.TargetDatabase != null &&
                (accessibleDatabaseIds == null || accessibleDatabaseIds.Contains(restore.TargetDatabase.Id));
            var type = restore.IsValidation ? "validation_restore" : isDatabaseImport ? "database_import" : isCleanProvision ? "database_provision" : "restore";
            jobs.Add(new JobListItemDto(
                type,
                new JobDetailDto(
                    restore.Id,
                    restore.Status.ToString().ToLower(),
                    restore.CreatedAt,
                    restore.StartedAt,
                    restore.CompletedAt,
                    restore.DurationMs,
                    FriendlyErrorParser.LocalizeJobError(restore.ErrorMessage),
                    restore.Attempts,
                    null,
                    !isDatabaseImport && !isCleanProvision && restore.SourceDatabase != null ? new
                    {
                        restore.SourceDatabase.Id,
                        restore.SourceDatabase.Name
                    } : null,
                    canViewTargetDatabase ? new
                    {
                        restore.TargetDatabase!.Id,
                        restore.TargetDatabase!.Name,
                        restore.TargetDatabase!.Host,
                        restore.TargetDatabase!.Port,
                        restore.TargetDatabase!.DatabaseName,
                        ConnectionString = (string?)null
                    } : null,
                    null,
                    restore.RestorePoint,
                    restore.SourceDatabase?.ServerId is null ? "managed_runtime" : "ssh",
                    null,
                    null,
                    "critical",
                    null
                )
            ));
        }

        foreach (var job in genericJobs)
        {
            jobs.Add(new JobListItemDto(
                job.Type.ToLower(),
                new JobDetailDto(
                    job.Id,
                    job.Status.ToString().ToLower(),
                    job.CreatedAt,
                    job.StartedAt,
                    job.FinishedAt,
                    job.FinishedAt.HasValue && job.StartedAt.HasValue ? (int?)(job.FinishedAt.Value - job.StartedAt.Value).TotalMilliseconds : null,
                    FriendlyErrorParser.LocalizeJobError(job.ErrorMessage),
                    EngineJobRelations.Attempts(job.RetryCount, job.StartedAt),
                    relations[job.Id].Database is { } databaseId
                        ? relatedNames.TryGetValue(databaseId, out var related) ? new { Id = (Guid?)related.Id, related.Name }
                            : new { Id = (Guid?)null, Name = EngineJobRelations.DeletedLabel } : null,
                    null,
                    relations[job.Id].Destination is { } destinationId && relatedNames.TryGetValue(destinationId, out var destination)
                        ? new { destination.Id, destination.Name, destination.Host, destination.Port, destination.DatabaseName } : null,
                    null,
                    null,
                    "managed_runtime",
                    job.PayloadJson,
                    job.ResultJson,
                    job.QueueName,
                    null,
                    true
                )
            ));
        }

        var filteredJobs = jobs.AsEnumerable();

        if (!string.IsNullOrWhiteSpace(request.Type))
        {
            var normalizedType = request.Type.ToLowerInvariant();
            filteredJobs = filteredJobs.Where(j => j.Type == normalizedType);
        }

        if (!string.IsNullOrWhiteSpace(request.Status))
        {
            var normalizedStatus = request.Status.ToLowerInvariant();
            filteredJobs = filteredJobs.Where(j => j.Job.Status == normalizedStatus);
        }

        var orderedJobs = filteredJobs
            .OrderByDescending(j => j.Job.CreatedAt)
            .ToList();

        return new JobsListDto(orderedJobs);
    }

    private static BranchRestoreOptions ParseBranchRestoreOptions(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new BranchRestoreOptions(null, null, null);
        }

        try
        {
            return JsonSerializer.Deserialize<BranchRestoreOptions>(raw) ?? new BranchRestoreOptions(null, null, null);
        }
        catch
        {
            return new BranchRestoreOptions(null, null, null);
        }
    }
}
