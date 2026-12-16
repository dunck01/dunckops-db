using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.Jobs;

public record ReprocessJobsBulkCommand(Guid CompanyId, Guid UserId, List<Guid> JobIds) : IRequest<int>;

public class ReprocessJobsBulkCommandHandler : IRequestHandler<ReprocessJobsBulkCommand, int>
{
    private readonly IApplicationDbContext _context;
    private readonly IBackgroundJobService _backgroundJobService;
    private readonly IAuthorizationService _authorizationService;
    private readonly IMediator _mediator;

    public ReprocessJobsBulkCommandHandler(
        IApplicationDbContext context,
        IBackgroundJobService backgroundJobService,
        IAuthorizationService authorizationService,
        IMediator mediator)
    {
        _context = context;
        _backgroundJobService = backgroundJobService;
        _authorizationService = authorizationService;
        _mediator = mediator;
    }

    public async Task<int> Handle(ReprocessJobsBulkCommand request, CancellationToken cancellationToken)
    {
        if (request.JobIds == null || !request.JobIds.Any())
        {
            return 0;
        }

        var requestedJobIds = request.JobIds.Distinct().ToList();
        var genericJobs = await _context.JobExecutions
            .Where(j => requestedJobIds.Contains(j.Id) && j.CompanyId == request.CompanyId)
            .ToListAsync(cancellationToken);
        var backups = await _context.Backups
            .Where(b => requestedJobIds.Contains(b.Id) && b.CompanyId == request.CompanyId)
            .ToListAsync(cancellationToken);
        var restores = await _context.RestoreJobs
            .Where(r => requestedJobIds.Contains(r.Id) && r.CompanyId == request.CompanyId)
            .ToListAsync(cancellationToken);

        var foundJobIds = genericJobs.Select(j => j.Id)
            .Concat(backups.Select(b => b.Id))
            .Concat(restores.Select(r => r.Id))
            .ToHashSet();
        if (requestedJobIds.Any(id => !foundJobIds.Contains(id)))
        {
            throw new NotFoundException("Um ou mais jobs não foram encontrados.", "job.not_found");
        }

        if (genericJobs.Count > 0 && !await _authorizationService.HasRoleAtLeastAsync(
                request.CompanyId, request.UserId, "admin", cancellationToken))
        {
            throw new NotFoundException("Um ou mais jobs não foram encontrados.", "job.not_found");
        }

        foreach (var backup in backups)
        {
            var database = await _authorizationService.AssertDatabasePermissionAsync(
                request.CompanyId, request.UserId, backup.DatabaseInstanceId, "backup", cancellationToken);
            if (database == null)
            {
                throw new NotFoundException("Um ou mais jobs não foram encontrados.", "job.not_found");
            }
        }

        foreach (var restore in restores)
        {
            var database = await _authorizationService.AssertDatabasePermissionAsync(
                request.CompanyId, request.UserId, restore.SourceDatabaseId, "restore", cancellationToken);
            if (database == null)
            {
                throw new NotFoundException("Um ou mais jobs não foram encontrados.", "job.not_found");
            }
        }

        int count = 0;
        var pendingEnqueues = new List<Action>();
        var engineJobIds = _context is IEngineDbContext engineDb
            ? await engineDb.EngineOperationExecutions.AsNoTracking()
                .Where(item => item.CompanyId == request.CompanyId && requestedJobIds.Contains(item.JobExecutionId))
                .Select(item => item.JobExecutionId).ToListAsync(cancellationToken)
            : new List<Guid>();

        foreach (var genericJob in genericJobs)
        {
            if (genericJob.Type is "engine_initial_protection") continue;
            if (engineJobIds.Contains(genericJob.Id))
            {
                if (await _mediator.Send(new EngineJobs.ResumeEnginePublicationCommand(
                        request.CompanyId, request.UserId, genericJob.Id), cancellationToken)) count++;
                continue;
            }

            if (genericJob.Status == JobStatus.Failed || genericJob.Status == JobStatus.DeadLetter)
            {
                genericJob.Status = JobStatus.Pending;
                genericJob.RetryCount = 0;
                genericJob.ErrorMessage = null;
                genericJob.FinishedAt = null;
                genericJob.StartedAt = null;

                var oldLogs = await _context.JobLogEvents
                    .Where(l => l.JobExecutionId == genericJob.Id)
                    .ToListAsync(cancellationToken);
                _context.JobLogEvents.RemoveRange(oldLogs);

                var jobId = genericJob.Id;
                var queueName = genericJob.QueueName;
                pendingEnqueues.Add(() => _backgroundJobService.EnqueueExecutionJob(jobId, queueName));
                count++;
            }
        }

        foreach (var backup in backups)
        {
            if (backup.Status == JobStatus.Failed || backup.Status == JobStatus.DeadLetter)
            {
                backup.Status = JobStatus.Pending;
                backup.Attempts = 0;
                backup.ErrorMessage = null;
                backup.CompletedAt = null;
                backup.StartedAt = null;

                var backupId = backup.Id.ToString();
                var backupType = backup.Type.ToString();
                pendingEnqueues.Add(() => _backgroundJobService.EnqueueBackupJob(backupId, backupType));
                count++;
            }
        }

        foreach (var restore in restores)
        {
            if (restore.Status == JobStatus.Failed || restore.Status == JobStatus.DeadLetter)
            {
                restore.Status = JobStatus.Pending;
                restore.Attempts = 0;
                restore.ErrorMessage = null;
                restore.CompletedAt = null;
                restore.StartedAt = null;

                var restoreId = restore.Id.ToString();
                pendingEnqueues.Add(() => _backgroundJobService.EnqueueRestoreJob(restoreId));
                count++;
            }
        }

        if (count > 0)
        {
            await _context.SaveChangesAsync(cancellationToken);

            foreach (var enqueue in pendingEnqueues)
            {
                enqueue();
            }
        }

        return count;
    }
}
