using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Queries.ControlPlane;
using DunckOps.Application.Commands.ControlPlane;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using System;
using System.Linq;

namespace DunckOps.Api.Endpoints;

public class AuditLogEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/projects/{projectId:guid}/audit-logs")
            .RequireAuthorization()
            .WithTags("Audit Logs");

        group.MapGet("/", async (
            Guid projectId,
            string? action,
            string? entityType,
            Guid? userId,
            Guid? databaseInstanceId,
            string? search,
            DateTime? from,
            DateTime? to,
            int? page,
            int? pageSize,
            IMediator mediator,
            HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var currentUserId = EndpointClaims.GetUserId(context);

            var (normalizedPage, normalizedPageSize) = PaginationHelper.Normalize(page ?? 1, pageSize ?? 50);

            var query = new GetAuditLogsQuery(
                companyId,
                currentUserId,
                projectId,
                action,
                entityType,
                userId,
                databaseInstanceId,
                search,
                from,
                to,
                normalizedPage,
                normalizedPageSize
            );

            var result = await mediator.Send(query);
            return Results.Ok(result);
        });

        group.MapPost("/verify", async (
            Guid projectId,
            IMediator mediator,
            HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new VerifyAuditLogsCommand(companyId, userId, projectId);
            var result = await mediator.Send(command);
            return Results.Ok(result);
        });
    }
}
