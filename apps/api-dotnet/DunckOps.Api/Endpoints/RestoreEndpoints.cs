using System.Linq;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Commands.Restores;
using DunckOps.Application.Queries.ControlPlane;
using DunckOps.Application.Queries.Restores;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Api.Endpoints;

public class RestoreEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").WithTags("Restores").RequireAuthorization();

        group.MapGet("/restore-jobs/{id}", async (Guid id, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new GetRestoreJobByIdQuery(companyId, userId, id);
            var job = await mediator.Send(query);

            if (job == null) throw new NotFoundException(LocalizedText.Select("Job de restore não encontrado ou sem permissão.", "Restore job not found or access denied."), "restore_job.not_found");

            return Results.Ok(new { restoreJob = job });
        });

        group.MapPost("/restores/preview", async (RestorePreviewRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new GetRestorePreviewQuery(companyId, userId, request.DatabaseInstanceId, request.RestorePoint, request.TargetDataDirectory);
            var result = await mediator.Send(query);

            return Results.Ok(new { preview = result.Preview });
        });

        group.MapPost("/databases/{id}/validate-restore", async (Guid id, ValidateRestoreRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new ValidateRestoreCommand(companyId, userId, id, request.RestorePoint);
            var result = await mediator.Send(command);

            return Results.Ok(new { restoreJob = result.RestoreJob });
        });

        group.MapPost("/databases/{id:guid}/restore-jobs", async (Guid id, CreateRestoreJobRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new CreateRestoreJobCommand(
                companyId,
                userId,
                id,
                request.RestorePoint,
                request.TargetName,
                request.TargetConnectionString,
                request.TargetDataDirectory,
                request.SourceDataDirectory,
                request.IsClone ?? false,
                request.BranchDatabaseName,
                request.BranchUsername,
                request.BranchPassword,
                request.BranchSourceMode,
                request.SourceBackupId
            );
            
            var restoreJob = await mediator.Send(command);

            return Results.Ok(new 
            { 
                restoreJob = new 
                {
                    id = restoreJob.Id,
                    sourceDatabaseId = restoreJob.SourceDatabaseId,
                    targetDatabaseId = restoreJob.TargetDatabaseId,
                    restorePoint = restoreJob.RestorePoint.ToString("o"),
                    status = restoreJob.Status.ToString().ToLower(),
                    requestedBy = restoreJob.RequestedBy,
                    errorMessage = restoreJob.ErrorMessage,
                    createdAt = restoreJob.CreatedAt.ToString("o"),
                    startedAt = restoreJob.StartedAt?.ToString("o"),
                    completedAt = restoreJob.CompletedAt?.ToString("o")
                }
            });
        });
    }
}

public record RestorePreviewRequest(Guid DatabaseInstanceId, string? RestorePoint, string? TargetDataDirectory);
public record ValidateRestoreRequest(string? RestorePoint);
public record CreateRestoreJobRequest(
    string RestorePoint,
    string TargetName,
    string? TargetConnectionString,
    string? TargetDataDirectory,
    string? SourceDataDirectory,
    bool? IsClone,
    string? BranchDatabaseName,
    string? BranchUsername,
    string? BranchPassword,
    string? BranchSourceMode,
    Guid? SourceBackupId = null
);
