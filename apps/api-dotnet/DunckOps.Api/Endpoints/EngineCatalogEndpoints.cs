using DunckOps.Application.Commands.EngineCatalog;
using MediatR;

namespace DunckOps.Api.Endpoints;

public sealed class EngineCatalogEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/engine-catalog/snapshots").RequireAuthorization()
            .RequireRateLimiting("sensitive").WithTags("EngineCatalog");
        group.MapGet("/", async (HttpContext context, IMediator mediator, CancellationToken ct,
            Guid? sourceId = null, int limit = 50) => Results.Ok(await mediator.Send(new ListEngineSnapshotsQuery(
                EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context), sourceId, limit), ct)));
        group.MapGet("/{id:guid}", async (Guid id, HttpContext context, IMediator mediator, CancellationToken ct) =>
        {
            var snapshot = await mediator.Send(new GetEngineSnapshotQuery(EndpointClaims.GetCompanyId(context),
                EndpointClaims.GetUserId(context), id), ct);
            return snapshot == null ? Results.NotFound() : Results.Ok(snapshot);
        });
    }
}
