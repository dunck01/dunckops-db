using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Commands.Restores;
using DunckOps.Application.Common.Security;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.Jobs;

public record GetJobByIdQuery(Guid CompanyId, Guid UserId, Guid JobId) : IRequest<JobListItemDto?>;

public class GetJobByIdQueryHandler : IRequestHandler<GetJobByIdQuery, JobListItemDto?>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;

    public GetJobByIdQueryHandler(IApplicationDbContext context, IAuthorizationService authorizationService)
    {
        _context = context;
        _authorizationService = authorizationService;
    }

    public async Task<JobListItemDto?> Handle(GetJobByIdQuery request, CancellationToken cancellationToken)
    {
        var accessibleBackupDatabaseIds = await _authorizationService.GetAccessibleDatabaseIdsForPermissionAsync(
            request.CompanyId, request.UserId, PermissionNames.ViewBackups, cancellationToken);
        var accessibleRestoreDatabaseIds = await _authorizationService.GetAccessibleDatabaseIdsForPermissionAsync(
            request.CompanyId, request.UserId, PermissionNames.ViewPitr, cancellationToken);
        var accessibleDatabaseIds = await _authorizationService.GetAccessibleDatabaseIdsForPermissionAsync(
            request.CompanyId, request.UserId, PermissionNames.DatabaseView, cancellationToken);

        var backupsQuery = _context.Backups
            .AsNoTracking()
            .Include(b => b.DatabaseInstance)
            .Where(b => b.Id == request.JobId && b.CompanyId == request.CompanyId);
        if (accessibleBackupDatabaseIds != null)
        {
            backupsQuery = backupsQuery.Where(b => accessibleBackupDatabaseIds.Contains(b.DatabaseInstanceId));
        }
        var backup = await backupsQuery.FirstOrDefaultAsync(cancellationToken);

        if (backup != null)
        {
            return new JobListItemDto(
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
                    backup.DatabaseInstance?.ServerId is null ? "managed_runtime" : "ssh"
                )
            );
        }

        var restoresQuery = _context.RestoreJobs
            .AsNoTracking()
            .Include(r => r.SourceDatabase)
            .Include(r => r.TargetDatabase)
            .Where(r => r.Id == request.JobId && r.CompanyId == request.CompanyId);
        if (accessibleRestoreDatabaseIds != null)
        {
            restoresQuery = restoresQuery.Where(r => accessibleRestoreDatabaseIds.Contains(r.SourceDatabaseId));
        }
        var restore = await restoresQuery.FirstOrDefaultAsync(cancellationToken);

        if (restore != null)
        {
            var branchOptions = ParseBranchRestoreOptions(restore.SourceDataDirectory);
            var isDatabaseImport = string.Equals(branchOptions.SourceMode, "connection_import", StringComparison.OrdinalIgnoreCase);
            var isCleanProvision = string.Equals(branchOptions.SourceMode, "provision_clean", StringComparison.OrdinalIgnoreCase);
            var canViewTargetDatabase = restore.TargetDatabase != null &&
                (accessibleDatabaseIds == null || accessibleDatabaseIds.Contains(restore.TargetDatabase.Id));
            var type = restore.IsValidation ? "validation_restore" : isDatabaseImport ? "database_import" : isCleanProvision ? "database_provision" : "restore";
            return new JobListItemDto(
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
                    isDatabaseImport || isCleanProvision ? JsonSerializer.Serialize(new
                    {
                        validationResult = restore.ValidationResult,
                        initialBackupId = canViewTargetDatabase ? branchOptions.InitialBackupId : null,
                        sourceLineageRecorded = false,
                        historicalStepEventsRecorded = branchOptions.ProtectionSteps?.Count > 0
                    }) : restore.IsClone ? JsonSerializer.Serialize(new
                    {
                        sourceBackupId = restore.SourceBackupId,
                        sourceMode = branchOptions.SourceMode == "current" ? "current" : "backup",
                        validationResult = restore.ValidationResult
                    }) : null,
                    "critical",
                    isDatabaseImport || isCleanProvision ? ProjectProtectionSteps(restore.Id, branchOptions, canViewTargetDatabase) : null
                )
            );
        }

        var isAdmin = await _authorizationService.HasRoleAtLeastAsync(
            request.CompanyId, request.UserId, "admin", cancellationToken);
        if (!isAdmin) return null;

        var genericJob = await _context.JobExecutions
            .AsNoTracking()
            .Include(j => j.LogEvents)
            .FirstOrDefaultAsync(j => j.Id == request.JobId && j.CompanyId == request.CompanyId, cancellationToken);

        if (genericJob != null && !EngineJobRelations.IsOrphan(genericJob.Type, genericJob.ProjectId))
        {
            var (relatedDatabaseId, relatedDestinationId) = EngineJobRelations.Ids(genericJob.PayloadJson, genericJob.ResultJson);
            if (relatedDatabaseId is null && genericJob.Type == "engine_operation" &&
                (await EngineJobRelations.OperationDatabasesAsync(_context, request.CompanyId, new[] { genericJob.Id }, cancellationToken))
                    .TryGetValue(genericJob.Id, out var operationDatabase))
                relatedDatabaseId = operationDatabase;
            var relatedIds = new[] { relatedDatabaseId, relatedDestinationId }.Where(id => id.HasValue).Select(id => id!.Value).ToList();
            var relatedNames = await _context.DatabaseInstances.AsNoTracking()
                .Where(d => d.CompanyId == request.CompanyId && relatedIds.Contains(d.Id))
                .Select(d => new { d.Id, d.Name, d.Host, d.Port, d.DatabaseName })
                .ToDictionaryAsync(d => d.Id, cancellationToken);
            var logs = genericJob.LogEvents
                .OrderBy(l => l.CreatedAt)
                .Select(l => new JobLogEventDto(
                    l.Id,
                    l.LogLevel,
                    l.Message,
                    l.MetadataJson,
                    l.CreatedAt
                ))
                .ToList();

            return new JobListItemDto(
                genericJob.Type.ToLower(),
                new JobDetailDto(
                    genericJob.Id,
                    genericJob.Status.ToString().ToLower(),
                    genericJob.CreatedAt,
                    genericJob.StartedAt,
                    genericJob.FinishedAt,
                    genericJob.FinishedAt.HasValue && genericJob.StartedAt.HasValue ? (int?)(genericJob.FinishedAt.Value - genericJob.StartedAt.Value).TotalMilliseconds : null,
                    FriendlyErrorParser.LocalizeJobError(genericJob.ErrorMessage),
                    EngineJobRelations.Attempts(genericJob.RetryCount, genericJob.StartedAt),
                    relatedDatabaseId is { } databaseId
                        ? relatedNames.TryGetValue(databaseId, out var related) ? new { Id = (Guid?)related.Id, related.Name }
                            : new { Id = (Guid?)null, Name = EngineJobRelations.DeletedLabel } : null,
                    null,
                    relatedDestinationId is { } destinationId && relatedNames.TryGetValue(destinationId, out var destination)
                        ? new { destination.Id, destination.Name, destination.Host, destination.Port, destination.DatabaseName } : null,
                    null,
                    null,
                    "managed_runtime",
                    genericJob.PayloadJson,
                    genericJob.ResultJson,
                    genericJob.QueueName,
                    logs,
                    true
                )
            );
        }

        return null;
    }

    private static List<JobLogEventDto> ProjectProtectionSteps(Guid jobId, BranchRestoreOptions options, bool canViewTarget)
    {
        var events = new List<JobLogEventDto>();
        foreach (var step in options.ProtectionSteps ?? new List<BranchProtectionStep>())
        {
            var message = step.Code switch
            {
                "database_provisioned" => LocalizedText.Select("Banco provisionado; proteção pendente.", "Database provisioned; protection pending."),
                "copy_completed" => LocalizedText.Select("Cópia concluída; proteção pendente.", "Copy completed; protection pending."),
                "protection_configured" => LocalizedText.Select("Configuração de proteção aplicada.", "Protection configuration applied."),
                "base_backup_verified" => LocalizedText.Select("Backup-base concluído e verificado.", "Base backup completed and verified."),
                "wal_archiving_verified" => LocalizedText.Select("Arquivamento WAL verificado. Isso não substitui um ensaio PITR.", "WAL archiving verified. This does not replace a PITR recovery test."),
                _ => null
            };
            if (message == null) continue;
            // Project only the allowlisted evidence, never the serialized options,
            // which may contain credentials from legacy provisioning jobs.
            var eventId = new Guid(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes($"{jobId:N}:{step.Code}")).AsSpan(0, 16));
            events.Add(new JobLogEventDto(eventId, "Info", message,
                JsonSerializer.Serialize(new { code = step.Code, backupId = canViewTarget ? step.BackupId : null }), step.At));
        }
        return events.OrderBy(e => e.CreatedAt).ToList();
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
