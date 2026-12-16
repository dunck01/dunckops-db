using System.Linq;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Commands.Backups;
using DunckOps.Application.Queries.Backups;
using DunckOps.Application.Queries.ControlPlane;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DunckOps.Api.Endpoints;

public class BackupEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").WithTags("Backups").RequireAuthorization();

        group.MapGet("/databases/{id}/backups", async (Guid id, int page = 1, int pageSize = 10, IMediator mediator = null!, HttpContext context = null!) =>
        {
            (page, pageSize) = PaginationHelper.Normalize(page, pageSize);
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new DunckOps.Application.Queries.ControlPlane.ListBackupsQuery(companyId, userId, id, page, pageSize);
            var result = await mediator.Send(query);

            if (result == null) throw new NotFoundException("Banco de dados não encontrado ou sem permissão.", "database.not_found");

            return Results.Ok(result);
        });

        group.MapGet("/backups/{id}", async (Guid id, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new GetBackupByIdQuery(companyId, userId, id);
            var backup = await mediator.Send(query);

            if (backup == null) throw new NotFoundException(LocalizedText.Select("Backup não encontrado ou sem permissão.", "Backup not found or access denied."), "backup.not_found");

            return Results.Ok(new { backup });
        });

        group.MapPost("/databases/{id:guid}/backups", async (Guid id, StartBackupRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new StartBackupCommand(companyId, userId, id, request.BackupType);
            var jobId = await mediator.Send(command);

            return Results.Ok(new { jobId });
        });

        group.MapGet("/databases/{id:guid}/pitr", async (Guid id, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new GetPitrStatusQuery(companyId, userId, id);
            var result = await mediator.Send(query);

            return Results.Ok(result);
        });

        group.MapPost("/backups/preview", async (BackupPreviewRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new GetBackupPreviewQuery(companyId, userId, request.DatabaseInstanceId);
            var result = await mediator.Send(query);

            return Results.Ok(new { preview = result.Preview });
        });

        group.MapDelete("/backups/{id:guid}", async (Guid id, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new DeleteBackupCommand(companyId, userId, id);
            var success = await mediator.Send(command);

            if (!success) throw new NotFoundException(LocalizedText.Select("Backup não encontrado.", "Backup not found."), "backup.not_found");

            return Results.Ok();
        });
    }
}

public record StartBackupRequest(string? BackupType);
public record BackupPreviewRequest(Guid DatabaseInstanceId);
