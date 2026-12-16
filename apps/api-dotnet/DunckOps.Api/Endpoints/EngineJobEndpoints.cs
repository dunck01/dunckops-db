using System.Text.Json;
using System.Text.Json.Serialization;
using DunckOps.Application.Commands.EngineJobs;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace DunckOps.Api.Endpoints;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class EnqueueEngineJobRequest
{
    public Guid SourceId { get; init; }
    public string Engine { get; init; } = string.Empty;
    public string Operation { get; init; } = string.Empty;
    public JsonElement Parameters { get; init; }
    public Guid? StorageConfigId { get; init; }
    public bool PublishRemote { get; init; }
    public Guid? JobId { get; init; }
    public override string ToString() => nameof(EnqueueEngineJobRequest);
}

public sealed class EngineJobEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/engine-jobs").RequireAuthorization()
            .RequireRateLimiting("operational-read").WithTags("EngineJobs");
        group.MapPost("/", async (EnqueueEngineJobRequest request, HttpContext context, IMediator mediator, CancellationToken ct) =>
        {
            var job = await mediator.Send(new EnqueueEngineJobCommand(new EngineJobSubmission(
                EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context), request.SourceId,
                request.Engine, request.Operation, request.Parameters, request.StorageConfigId, request.PublishRemote, request.JobId)), ct);
            return Results.Accepted($"/api/v1/engine-jobs/{job.JobId:D}", job);
        }).RequireRateLimiting("sensitive").WithMetadata(new RequestSizeLimitAttribute(65536));
        group.MapGet("/", async (HttpContext context, IMediator mediator, CancellationToken ct, int limit = 50) =>
            Results.Ok(await mediator.Send(new ListEngineJobsQuery(EndpointClaims.GetCompanyId(context),
                EndpointClaims.GetUserId(context), limit), ct)));
        group.MapGet("/{jobId:guid}", async (Guid jobId, HttpContext context, IMediator mediator, CancellationToken ct) =>
        {
            var job = await mediator.Send(new GetEngineJobQuery(EndpointClaims.GetCompanyId(context),
                EndpointClaims.GetUserId(context), jobId), ct);
            return job == null ? Results.NotFound() : Results.Ok(job);
        });
        group.MapPost("/{jobId:guid}/cancel", async (Guid jobId, HttpContext context, IMediator mediator, CancellationToken ct) =>
            await mediator.Send(new CancelEngineJobCommand(EndpointClaims.GetCompanyId(context),
                EndpointClaims.GetUserId(context), jobId), ct) ? Results.NoContent() : Results.Conflict(new { code = "engine_job.cancel_not_safe" })).RequireRateLimiting("sensitive");
        group.MapPost("/{jobId:guid}/resume-publish", async (Guid jobId, HttpContext context, IMediator mediator, CancellationToken ct) =>
            await mediator.Send(new ResumeEnginePublicationCommand(EndpointClaims.GetCompanyId(context),
                EndpointClaims.GetUserId(context), jobId), ct) ? Results.Accepted() : Results.Conflict(new { code = "engine_job.publication_not_resumable" })).RequireRateLimiting("sensitive");
    }
}
