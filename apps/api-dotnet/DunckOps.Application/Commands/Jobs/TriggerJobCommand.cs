using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.Jobs;

public record TriggerJobCommand(
    Guid CompanyId,
    Guid UserId,
    string Type,
    string? PayloadJson,
    string QueueName,
    int MaxRetries,
    Guid? ProjectId = null
) : IRequest<Guid>;

public class TriggerJobCommandHandler : IRequestHandler<TriggerJobCommand, Guid>
{
    private readonly IApplicationDbContext _context;
    private readonly IBackgroundJobService _backgroundJobService;
    private readonly IAuthorizationService _authorizationService;

    public TriggerJobCommandHandler(
        IApplicationDbContext context,
        IBackgroundJobService backgroundJobService,
        IAuthorizationService authorizationService)
    {
        _context = context;
        _backgroundJobService = backgroundJobService;
        _authorizationService = authorizationService;
    }

    public async Task<Guid> Handle(TriggerJobCommand request, CancellationToken cancellationToken)
    {
        if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
            throw new ForbiddenException("Apenas administradores podem criar jobs genéricos.", "job.admin_required");

        if (request.ProjectId.HasValue && !await _context.Projects.AsNoTracking()
                .AnyAsync(project => project.Id == request.ProjectId && project.CompanyId == request.CompanyId, cancellationToken))
            throw new NotFoundException("Projeto não encontrado.", "project.not_found");

        var execution = new JobExecution
        {
            CompanyId = request.CompanyId,
            ProjectId = request.ProjectId,
            Type = request.Type,
            Status = JobStatus.Pending,
            QueueName = string.IsNullOrWhiteSpace(request.QueueName) ? "default" : request.QueueName,
            PayloadJson = request.PayloadJson,
            RetryCount = 0,
            MaxRetries = request.MaxRetries <= 0 ? 3 : request.MaxRetries
        };

        _context.JobExecutions.Add(execution);
        await _context.SaveChangesAsync(cancellationToken);

        _backgroundJobService.EnqueueExecutionJob(execution.Id, execution.QueueName);

        return execution.Id;
    }
}
