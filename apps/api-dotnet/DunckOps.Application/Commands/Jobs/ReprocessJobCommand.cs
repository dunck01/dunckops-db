using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Application.Commands.Jobs;

public record ReprocessJobCommand(Guid CompanyId, Guid UserId, Guid JobId) : IRequest<bool>;

public class ReprocessJobCommandHandler : IRequestHandler<ReprocessJobCommand, bool>
{
    private readonly IApplicationDbContext _context;
    private readonly IBackgroundJobService _backgroundJobService;
    private readonly IAuthorizationService _authorizationService;
    private readonly IMediator _mediator;

    public ReprocessJobCommandHandler(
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

    public async Task<bool> Handle(ReprocessJobCommand request, CancellationToken cancellationToken)
    {
        // 1. Check for generic JobExecutions
        var genericJob = await _context.JobExecutions
            .FirstOrDefaultAsync(j => j.Id == request.JobId && j.CompanyId == request.CompanyId, cancellationToken);

        if (genericJob != null)
        {
            if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
            {
                throw new NotFoundException(LocalizedText.Select("Job não encontrado.", "Job not found."), "job.not_found");
            }

            if (_context is IEngineDbContext engineDb && await engineDb.EngineOperationExecutions.AsNoTracking().AnyAsync(
                    item => item.JobExecutionId == genericJob.Id && item.CompanyId == request.CompanyId, cancellationToken))
                return await _mediator.Send(new EngineJobs.ResumeEnginePublicationCommand(
                    request.CompanyId, request.UserId, request.JobId), cancellationToken);

            if (genericJob.Status != JobStatus.Failed && genericJob.Status != JobStatus.DeadLetter)
            {
                return false;
            }
            // A restore into a new database already created (and preserved) its destination: replaying the same payload
            // would collide with it and overwrite the failure evidence. A new restore starts from the wizard.
            if (genericJob.Type is "engine_initial_protection" or "engine_database_restore") return false;

            genericJob.Status = JobStatus.Pending;
            genericJob.RetryCount = 0;
            genericJob.ErrorMessage = null;
            genericJob.FinishedAt = null;
            genericJob.StartedAt = null;
            
            // Clean up old log events to restart timeline
            var oldLogs = await _context.JobLogEvents
                .Where(l => l.JobExecutionId == genericJob.Id)
                .ToListAsync(cancellationToken);
            _context.JobLogEvents.RemoveRange(oldLogs);

            await _context.SaveChangesAsync(cancellationToken);

            _backgroundJobService.EnqueueExecutionJob(genericJob.Id, genericJob.QueueName);
            return true;
        }

        // 2. Check for traditional backup jobs
        var backup = await _context.Backups
            .FirstOrDefaultAsync(b => b.Id == request.JobId && b.CompanyId == request.CompanyId, cancellationToken);

        if (backup != null)
        {
            var database = await _authorizationService.AssertDatabasePermissionAsync(
                request.CompanyId, request.UserId, backup.DatabaseInstanceId, "backup", cancellationToken);
            if (database == null) throw new NotFoundException(LocalizedText.Select("Job não encontrado.", "Job not found."), "job.not_found");

            if (backup.Status != JobStatus.Failed && backup.Status != JobStatus.DeadLetter) return false;

            backup.Status = JobStatus.Pending;
            backup.Attempts = 0;
            backup.ErrorMessage = null;
            backup.CompletedAt = null;
            backup.StartedAt = null;

            await _context.SaveChangesAsync(cancellationToken);

            _backgroundJobService.EnqueueBackupJob(backup.Id.ToString(), backup.Type.ToString());
            return true;
        }

        // 3. Check for traditional restore jobs
        var restore = await _context.RestoreJobs
            .FirstOrDefaultAsync(r => r.Id == request.JobId && r.CompanyId == request.CompanyId, cancellationToken);

        if (restore != null)
        {
            var database = await _authorizationService.AssertDatabasePermissionAsync(
                request.CompanyId, request.UserId, restore.SourceDatabaseId, "restore", cancellationToken);
            if (database == null) throw new NotFoundException(LocalizedText.Select("Job não encontrado.", "Job not found."), "job.not_found");

            if (restore.Status != JobStatus.Failed && restore.Status != JobStatus.DeadLetter) return false;

            restore.Status = JobStatus.Pending;
            restore.Attempts = 0;
            restore.ErrorMessage = null;
            restore.CompletedAt = null;
            restore.StartedAt = null;

            await _context.SaveChangesAsync(cancellationToken);

            _backgroundJobService.EnqueueRestoreJob(restore.Id.ToString());
            return true;
        }

        return false;
    }
}
