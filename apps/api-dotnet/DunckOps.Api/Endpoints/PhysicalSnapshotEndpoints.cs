using DunckOps.Application.Commands.PhysicalSnapshots;
using DunckOps.Application.Interfaces;
using MediatR;

namespace DunckOps.Api.Endpoints;

public sealed class PhysicalSnapshotEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/physical-snapshots", async (PhysicalSnapshotInput request,
            IMediator mediator, HttpContext context, CancellationToken cancellationToken) =>
            Results.Ok(await mediator.Send(new CreatePhysicalSnapshotCommand(
                EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context), request), cancellationToken)))
            .RequireAuthorization().RequireRateLimiting("sensitive")
            .WithTags("PhysicalSnapshots")
            .WithSummary("Prepara snapshot físico manual do datadir completo da instância local.")
            .WithDescription("MySQL/MariaDB apenas. Exige consentimento para bloqueios breves. Não registra backup, não valida restore, não criptografa e não habilita PITR.")
            .Produces<PhysicalSnapshotResult>();
    }
}
