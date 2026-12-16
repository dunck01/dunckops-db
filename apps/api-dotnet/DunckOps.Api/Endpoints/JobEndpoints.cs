using System;
using System.Linq;
using DunckOps.Application.Commands.Jobs;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Queries.Jobs;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Api.Endpoints;

public class JobEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").WithTags("Jobs").RequireAuthorization();

        group.MapGet("/jobs", async (string? type, string? status, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new ListJobsQuery(companyId, userId, type, status);
            var result = await mediator.Send(query);

            return Results.Ok(result);
        });

        group.MapGet("/jobs/{id:guid}", async (Guid id, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new GetJobByIdQuery(companyId, userId, id);
            var result = await mediator.Send(query);

            if (result == null) throw new NotFoundException(LocalizedText.Select("Job não encontrado.", "Job not found."), "job.not_found");

            return Results.Ok(result);
        });

        group.MapPost("/jobs/{id:guid}/reprocess", async (Guid id, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new ReprocessJobCommand(companyId, userId, id);
            var result = await mediator.Send(command);

            if (!result) return Results.BadRequest(new { error = DunckOps.Application.Common.Helpers.LocalizedText.Select(
                "Não foi possível reprocessar este job. Verifique se ele falhou ou está na DLQ e se o tipo permite reenvio.",
                "This job could not be reprocessed. Check that it failed or is in the DLQ and that its type allows resubmission.") });

            return Results.Ok(new { message = DunckOps.Application.Common.Helpers.LocalizedText.Select("Job reprocessado com sucesso. Executando...", "Job resubmitted. Running...") });
        });

        group.MapPost("/jobs/{id:guid}/pause", (Guid id, IMediator mediator, HttpContext context) =>
            ControlJobAsync(id, JobControlAction.Pause, mediator, context));

        group.MapPost("/jobs/{id:guid}/resume", (Guid id, IMediator mediator, HttpContext context) =>
            ControlJobAsync(id, JobControlAction.Resume, mediator, context));

        group.MapPost("/jobs/{id:guid}/cancel", (Guid id, IMediator mediator, HttpContext context) =>
            ControlJobAsync(id, JobControlAction.Cancel, mediator, context));

        group.MapDelete("/jobs/{id:guid}", (Guid id, IMediator mediator, HttpContext context) =>
            ControlJobAsync(id, JobControlAction.Delete, mediator, context));

        group.MapPost("/jobs/reprocess-bulk", async (ReprocessJobsBulkRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new ReprocessJobsBulkCommand(companyId, userId, request.JobIds);
            var result = await mediator.Send(command);

            return Results.Ok(new { message = $"{result} job(s) reenfileirado(s) com sucesso para execução." });
        });

        group.MapPost("/jobs/trigger", async (TriggerJobRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new DunckOps.Application.Commands.Jobs.TriggerJobCommand(
                companyId,
                userId,
                request.Type,
                request.PayloadJson,
                request.QueueName ?? "default",
                request.MaxRetries <= 0 ? 3 : request.MaxRetries,
                request.ProjectId
            );

            var jobId = await mediator.Send(command);

            return Results.Accepted($"/api/v1/jobs/{jobId}", new { jobId });
        });
    }

    private static async Task<IResult> ControlJobAsync(
        Guid id,
        JobControlAction action,
        IMediator mediator,
        HttpContext context)
    {
        var result = await mediator.Send(new ControlJobCommand(
            EndpointClaims.GetCompanyId(context),
            EndpointClaims.GetUserId(context),
            id,
            action));
        return result.Success
            ? Results.Ok(new { status = result.Status, deleted = result.Deleted })
            : Results.BadRequest(new { error = result.Error, status = result.Status });
    }
}

public record TriggerJobRequest(
    string Type,
    string? PayloadJson,
    string? QueueName,
    int MaxRetries,
    Guid? ProjectId
);

public record ReprocessJobsBulkRequest(List<Guid> JobIds);
