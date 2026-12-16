using System.Linq;
using DunckOps.Application.Queries.Metrics;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DunckOps.Api.Endpoints;

public class MetricsEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").WithTags("Metrics").RequireAuthorization();

        group.MapGet("/databases/{id}/metrics", async (Guid id, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new GetDatabaseMetricsQuery(companyId, userId, id);
            var result = await mediator.Send(query);

            return Results.Ok(new
            {
                latestSnapshot = result.LatestSnapshot,
                history = result.History,
                advancedMetricsEnabled = result.AdvancedMetricsEnabled
            });
        });

        group.MapGet("/databases/{id}/pitr/timeline", async (Guid id, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new GetPitrTimelineQuery(companyId, userId, id);
            var result = await mediator.Send(query);

            return Results.Ok(new
            {
                timeline = result.Timeline,
                window = result.Window,
                events = result.Events,
                gaps = result.Gaps
            });
        });

        group.MapGet("/databases/{id}/queries/trending", async (
            Guid id, 
            string? period, 
            int? top, 
            IMediator mediator, 
            HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new GetQueryPerformanceTrendingQuery(companyId, userId, id, period ?? "24h", top ?? 10);
            var result = await mediator.Send(query);

            return Results.Ok(new
            {
                trends = result.Trends,
                advancedMetricsEnabled = result.AdvancedMetricsEnabled
            });
        });
    }
}
