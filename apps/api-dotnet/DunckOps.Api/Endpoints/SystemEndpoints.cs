using System.Threading.Tasks;
using DunckOps.Application.Common.Utils;
using DunckOps.Application.Commands.ControlPlane;
using DunckOps.Application.Queries.ControlPlane;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DunckOps.Api.Endpoints;

public class SystemEndpoints : IEndpoint
{
    public record UpdateRequest(string TargetVersion);
    public record RollbackRequest(string TargetVersion, bool RestoreControlDb);
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/system").WithTags("System").RequireAuthorization();

        // supportLinks: the panel shows a discreet static link to the project's sponsors page (no tracking, unlocks
        // nothing). Installers that resell or white-label can hide it with DUNCKOPS_HIDE_SUPPORT_LINKS=true.
        group.MapGet("/version", (Microsoft.Extensions.Configuration.IConfiguration configuration) => Results.Ok(new
        {
            version = AppVersionResolver.GetCurrentVersion(),
            supportLinks = !string.Equals(configuration["DUNCKOPS_HIDE_SUPPORT_LINKS"], "true", System.StringComparison.OrdinalIgnoreCase)
        }));

        group.MapGet("/engine-surface", async (IMediator mediator, HttpContext context) =>
            Results.Ok(await mediator.Send(new GetEngineSurfaceQuery(), context.RequestAborted)));

        group.MapGet("/update-status", async (IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new GetUpdateStatusQuery(companyId, userId);
            var result = await mediator.Send(query);

            return Results.Ok(result);
        });

        group.MapPost("/update", async (UpdateRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new TriggerSystemUpdateCommand(companyId, userId, request.TargetVersion);
            var result = await mediator.Send(command, context.RequestAborted);

            return Results.Accepted(value: result);
        }).RequireRateLimiting("sensitive");

        group.MapPost("/rollback", async (RollbackRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new TriggerSystemRollbackCommand(companyId, userId, request.TargetVersion, request.RestoreControlDb);
            var result = await mediator.Send(command, context.RequestAborted);

            return Results.Accepted(value: result);
        }).RequireRateLimiting("sensitive");
    }
}
