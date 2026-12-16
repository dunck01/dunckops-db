using DunckOps.Application.Commands;
using DunckOps.Application.Queries;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace DunckOps.Api.Endpoints;

public class ThemeEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("api/v1/theme").WithTags("Theme");

        group.MapGet("", GetTheme);
        group.MapPut("", UpdateTheme).RequireAuthorization();
    }

    private static async Task<IResult> GetTheme(
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        var query = new GetThemeQuery();
        var theme = await mediator.Send(query, cancellationToken);
        return Results.Ok(theme);
    }

    private static async Task<IResult> UpdateTheme(
        [FromBody] UpdateThemeRequest request,
        [FromServices] IMediator mediator,
        CancellationToken cancellationToken)
    {
        var command = new UpdateThemeCommand(request.Hue, request.Saturation);
        await mediator.Send(command, cancellationToken);
        return Results.NoContent();
    }
}

public sealed record UpdateThemeRequest(float? Hue, float? Saturation);
