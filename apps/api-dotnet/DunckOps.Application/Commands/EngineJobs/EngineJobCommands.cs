using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Interfaces;
using MediatR;

namespace DunckOps.Application.Commands.EngineJobs;

public sealed record EnqueueEngineJobCommand(EngineJobSubmission Submission)
    : IRequest<EngineJobView>, IAuditableCommand
{
    public string ActionName => "engine_job.enqueue";
    public string EntityType => "EngineOperationExecution";
    public Guid? EntityId => null;
    public object AuditMetadata => new { Submission.SourceId, Submission.Engine, Submission.Operation };
    public override string ToString() => nameof(EnqueueEngineJobCommand);
}

public sealed record GetEngineJobQuery(Guid CompanyId, Guid UserId, Guid JobId) : IRequest<EngineJobView?>;
public sealed record ListEngineJobsQuery(Guid CompanyId, Guid UserId, int Limit = 50) : IRequest<IReadOnlyList<EngineJobView>>;
public sealed record CancelEngineJobCommand(Guid CompanyId, Guid UserId, Guid JobId) : IRequest<bool>;
public sealed record ResumeEnginePublicationCommand(Guid CompanyId, Guid UserId, Guid JobId) : IRequest<bool>;

public sealed class EngineJobHandlers(IEngineJobPersistence persistence, IEngineJobAdmission admission,
    IEngineJobQueue queue, IAuthorizationService authorization)
    : IRequestHandler<EnqueueEngineJobCommand, EngineJobView>,
      IRequestHandler<GetEngineJobQuery, EngineJobView?>,
      IRequestHandler<ListEngineJobsQuery, IReadOnlyList<EngineJobView>>,
      IRequestHandler<CancelEngineJobCommand, bool>,
      IRequestHandler<ResumeEnginePublicationCommand, bool>
{
    private async Task Authorize(Guid companyId, Guid userId, CancellationToken ct)
    {
        if (!await authorization.HasRoleAtLeastAsync(companyId, userId, "admin", ct))
            throw new ForbiddenException();
    }

    public async Task<EngineJobView> Handle(EnqueueEngineJobCommand request, CancellationToken ct)
    {
        var submission = request.Submission;
        await Authorize(submission.CompanyId, submission.UserId, ct);
        if (submission.SourceId == Guid.Empty || submission.Parameters.ValueKind != System.Text.Json.JsonValueKind.Object)
            throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Source e parâmetros inválidos.", "Invalid source and parameters."));
        await admission.ValidateAsync(submission, ct);
        var job = await persistence.CreateAsync(submission, ct);
        queue.Enqueue(job.JobId, Queue(submission.Operation));
        return job;
    }

    public async Task<EngineJobView?> Handle(GetEngineJobQuery request, CancellationToken ct)
    {
        await Authorize(request.CompanyId, request.UserId, ct);
        return await persistence.GetAsync(request.CompanyId, request.JobId, ct);
    }

    public async Task<IReadOnlyList<EngineJobView>> Handle(ListEngineJobsQuery request, CancellationToken ct)
    {
        await Authorize(request.CompanyId, request.UserId, ct);
        return await persistence.ListAsync(request.CompanyId, Math.Clamp(request.Limit, 1, 100), ct);
    }

    public async Task<bool> Handle(CancelEngineJobCommand request, CancellationToken ct)
    {
        await Authorize(request.CompanyId, request.UserId, ct);
        return await persistence.CancelQueuedAsync(request.CompanyId, request.JobId, ct);
    }

    public async Task<bool> Handle(ResumeEnginePublicationCommand request, CancellationToken ct)
    {
        await Authorize(request.CompanyId, request.UserId, ct);
        if (!await persistence.RequestPublicationAsync(request.CompanyId, request.JobId, ct)) return false;
        queue.Enqueue(request.JobId, "backup");
        return true;
    }

    private static string Queue(string operation) => operation switch
    {
        "physical-snapshot" or "snapshot" => "backup",
        "restore" or "verify-restore" or "restore-pitr" => "restore",
        _ => "replication"
    };
}
