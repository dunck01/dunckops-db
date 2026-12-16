using System;
using System.Linq;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Commands.Alerts;
using DunckOps.Application.Queries.Alerts;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Api.Endpoints;

public class AlertEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").WithTags("Alerts").RequireAuthorization();

        group.MapGet("/alerts", async (string? status, string? type, string? severity, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new ListAlertsQuery(companyId, userId, status, type, severity);
            var result = await mediator.Send(query);

            return Results.Ok(result);
        });

        group.MapPost("/alerts/{id:guid}/acknowledge", async (Guid id, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new AcknowledgeAlertCommand(companyId, userId, id);
            var result = await mediator.Send(command);

            if (!result) throw new NotFoundException(LocalizedText.Select("Alerta não encontrado.", "Alert not found."), "alert.not_found");

            return Results.Ok(new { success = true });
        });
    }
}
