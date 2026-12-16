using DunckOps.Application.Interfaces;
using DunckOps.Application.Queries.Jobs;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.Jobs;

public enum JobControlAction
{
    Pause,
    Resume,
    Cancel,
    Delete
}

public record ControlJobCommand(Guid CompanyId, Guid UserId, Guid JobId, JobControlAction Action)
    : IRequest<JobControlResult>;

public record JobControlResult(bool Success, string? Error, string? Status = null, bool Deleted = false);

public sealed class ControlJobCommandHandler
    : IRequestHandler<ControlJobCommand, JobControlResult>
{
    private readonly IApplicationDbContext _context;
    private readonly IBackgroundJobService _backgroundJobService;
    private readonly IJobLogPublisher _logPublisher;
    private readonly IAuthorizationService _authorizationService;
    private readonly IMediator _mediator;

    public ControlJobCommandHandler(
        IApplicationDbContext context,
        IBackgroundJobService backgroundJobService,
        IJobLogPublisher logPublisher,
        IAuthorizationService authorizationService,
        IMediator mediator)
    {
        _context = context;
        _backgroundJobService = backgroundJobService;
        _logPublisher = logPublisher;
        _authorizationService = authorizationService;
        _mediator = mediator;
    }

    public async Task<JobControlResult> Handle(
        ControlJobCommand request,
        CancellationToken cancellationToken)
    {
        if (!await _authorizationService.HasRoleAtLeastAsync(
                request.CompanyId,
                request.UserId,
                "admin",
                cancellationToken))
        {
            return new JobControlResult(false, "Apenas administradores podem controlar execuções operacionais.");
        }

        var job = await _context.JobExecutions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                item => item.Id == request.JobId && item.CompanyId == request.CompanyId,
                cancellationToken);

        if (job == null)
        {
            var isOperationalRecord = await _context.Backups
                .AsNoTracking()
                .AnyAsync(item => item.Id == request.JobId && item.CompanyId == request.CompanyId, cancellationToken) ||
                await _context.RestoreJobs
                    .AsNoTracking()
                    .AnyAsync(item => item.Id == request.JobId && item.CompanyId == request.CompanyId, cancellationToken);
            return isOperationalRecord
                ? new JobControlResult(false, "Backups e restores não podem ser controlados por este fluxo porque seus registros fazem parte da cadeia de restauração.")
                : new JobControlResult(false, "Job não encontrado.");
        }

        if (_context is IEngineDbContext engineDb && await engineDb.EngineOperationExecutions.AsNoTracking().AnyAsync(
                item => item.JobExecutionId == job.Id && item.CompanyId == request.CompanyId, cancellationToken))
        {
            if (request.Action != JobControlAction.Cancel)
                return new(false, DunckOps.Application.Common.Helpers.LocalizedText.Select("Operações nativas não permitem pausa, retomada genérica ou exclusão; use reconciliação ou resume-publish.", "Native operations do not allow pause, generic resume or deletion; use reconciliation or resume-publish."));
            var cancelled = await _mediator.Send(new EngineJobs.CancelEngineJobCommand(
                request.CompanyId, request.UserId, request.JobId), cancellationToken);
            return new(cancelled, cancelled ? null : "Cancelamento permitido somente antes do despacho nativo.",
                cancelled ? "cancelled" : null);
        }

        return request.Action switch
        {
            JobControlAction.Pause => await PauseAsync(job, cancellationToken),
            JobControlAction.Resume => await ResumeAsync(job, cancellationToken),
            JobControlAction.Cancel => await CancelAsync(job, cancellationToken),
            JobControlAction.Delete => await DeleteAsync(job, cancellationToken),
            _ => new JobControlResult(false, "Ação de controle inválida.")
        };
    }

    private async Task<JobControlResult> PauseAsync(JobExecution job, CancellationToken cancellationToken)
    {
        if (job.Status == JobStatus.Pending)
        {
            if (await SetStatusAsync(job.Id, JobStatus.Pending, JobStatus.Paused, cancellationToken) == 0)
            {
                return ConcurrentChange(job);
            }
            job.Status = JobStatus.Paused;
            await SaveControlEventAsync(job, "Execução pausada antes de iniciar.", cancellationToken);
            return Success(job);
        }

        if (job.Status == JobStatus.Running)
        {
            if (await SetStatusAsync(job.Id, JobStatus.Running, JobStatus.PauseRequested, cancellationToken) == 0)
            {
                return ConcurrentChange(job);
            }
            job.Status = JobStatus.PauseRequested;
            await SaveControlEventAsync(job, "Pausa solicitada. Aguardando um ponto seguro da execução.", cancellationToken);
            return Success(job);
        }

        return InvalidState(job, "Somente jobs pendentes ou em execução podem ser pausados.");
    }

    private async Task<JobControlResult> ResumeAsync(JobExecution job, CancellationToken cancellationToken)
    {
        if (job.Status != JobStatus.Paused)
        {
            return InvalidState(job, "Somente jobs pausados podem ser retomados.");
        }

        var resumed = await _context.JobExecutions
            .Where(item => item.Id == job.Id && item.Status == JobStatus.Paused)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, JobStatus.Pending)
                .SetProperty(item => item.StartedAt, (DateTime?)null)
                .SetProperty(item => item.FinishedAt, (DateTime?)null)
                .SetProperty(item => item.ErrorMessage, (string?)null), cancellationToken);
        if (resumed == 0)
        {
            return ConcurrentChange(job);
        }
        job.Status = JobStatus.Pending;
        try
        {
            _backgroundJobService.EnqueueExecutionJob(job.Id, job.QueueName);
        }
        catch (Exception ex)
        {
            await _context.JobExecutions
                .Where(item => item.Id == job.Id && item.Status == JobStatus.Pending)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.Status, JobStatus.Paused)
                    .SetProperty(item => item.ErrorMessage, $"Não foi possível reenfileirar o job: {ex.Message}"), cancellationToken);
            job.Status = JobStatus.Paused;
            job.ErrorMessage = $"Não foi possível reenfileirar o job: {ex.Message}";
            return new JobControlResult(false, job.ErrorMessage, Status(job));
        }

        await SaveControlEventAsync(job, "Execução retomada e reenfileirada.", cancellationToken);

        return Success(job);
    }

    private async Task<JobControlResult> CancelAsync(JobExecution job, CancellationToken cancellationToken)
    {
        if (job.Status is JobStatus.Pending or JobStatus.Paused)
        {
            if (await SetStatusAsync(job.Id, job.Status, JobStatus.Cancelled, cancellationToken, DateTime.UtcNow) == 0)
            {
                return ConcurrentChange(job);
            }
            job.Status = JobStatus.Cancelled;
            job.FinishedAt = DateTime.UtcNow;
            await SaveControlEventAsync(job, "Execução cancelada.", cancellationToken);
            return Success(job);
        }

        if (job.Status is JobStatus.Running or JobStatus.PauseRequested)
        {
            if (await SetStatusAsync(job.Id, job.Status, JobStatus.CancellationRequested, cancellationToken) == 0)
            {
                return ConcurrentChange(job);
            }
            job.Status = JobStatus.CancellationRequested;
            await SaveControlEventAsync(job, "Cancelamento solicitado. Aguardando rollback ou ponto seguro.", cancellationToken);
            return Success(job);
        }

        return InvalidState(job, "Somente jobs pendentes, pausados ou em execução podem ser cancelados.");
    }

    private async Task<JobControlResult> DeleteAsync(JobExecution job, CancellationToken cancellationToken)
    {
        if (job.Status is not (JobStatus.Completed or JobStatus.Failed or JobStatus.DeadLetter or JobStatus.Cancelled))
        {
            return InvalidState(job, "Cancele ou finalize o job antes de excluí-lo.");
        }

        var deleted = await _context.JobExecutions
            .Where(item => item.Id == job.Id &&
                (item.Status == JobStatus.Completed ||
                 item.Status == JobStatus.Failed ||
                 item.Status == JobStatus.DeadLetter ||
                 item.Status == JobStatus.Cancelled))
            .ExecuteDeleteAsync(cancellationToken);
        if (deleted == 0)
        {
            return ConcurrentChange(job);
        }
        return new JobControlResult(true, null, null, true);
    }

    private Task<int> SetStatusAsync(
        Guid jobId,
        JobStatus expectedStatus,
        JobStatus status,
        CancellationToken cancellationToken,
        DateTime? finishedAt = null) =>
        _context.JobExecutions
            .Where(item => item.Id == jobId && item.Status == expectedStatus)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(item => item.Status, status)
                .SetProperty(item => item.FinishedAt, finishedAt), cancellationToken);

    private async Task SaveControlEventAsync(
        JobExecution job,
        string message,
        CancellationToken cancellationToken)
    {
        var log = new JobLogEvent
        {
            JobExecutionId = job.Id,
            LogLevel = "Info",
            Message = message
        };
        _context.JobLogEvents.Add(log);
        await _context.SaveChangesAsync(cancellationToken);
        try
        {
            await _logPublisher.PublishLogAsync(job.Id, new JobLogEventDto(
                log.Id,
                log.LogLevel,
                log.Message,
                log.MetadataJson,
                log.CreatedAt));
            await _logPublisher.PublishJobStatusAsync(job.Id, Status(job), job.FinishedAt);
        }
        catch
        {
            // The persisted control state must not depend on realtime delivery.
        }
    }

    private static JobControlResult Success(JobExecution job) =>
        new(true, null, Status(job));

    private static JobControlResult InvalidState(JobExecution job, string error) =>
        new(false, error, Status(job));

    private static JobControlResult ConcurrentChange(JobExecution job) =>
        new(false, "O estado do job mudou durante a operação. Atualize a página e tente novamente.", Status(job));

    private static string Status(JobExecution job) => job.Status.ToString().ToLowerInvariant();
}
