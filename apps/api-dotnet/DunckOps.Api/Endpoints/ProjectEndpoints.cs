using System.Linq;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Commands.ControlPlane;
using DunckOps.Application.Queries.ControlPlane;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DunckOps.Api.Endpoints;

public class ProjectEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/projects").WithTags("Projects").RequireAuthorization();

        group.MapGet("/", async (int page = 1, int pageSize = 10, string? search = null, IMediator mediator = null!, HttpContext context = null!) =>
        {
            (page, pageSize) = PaginationHelper.Normalize(page, pageSize);
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new ListProjectsQuery(companyId, userId, search, page, pageSize);
            var result = await mediator.Send(query);

            return Results.Ok(result);
        });

        group.MapGet("/{id}", async (Guid id, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new GetProjectByIdQuery(companyId, userId, id);
            var project = await mediator.Send(query);

            if (project == null) throw new NotFoundException("Projeto não encontrado.", "project.not_found");

            return Results.Ok(new { project });
        });

        group.MapPost("/", async (CreateProjectRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new CreateProjectCommand(companyId, userId, request.Name, request.Slug);
            var projectId = await mediator.Send(command);

            return Results.Created($"/api/v1/projects/{projectId}", new { project = new { id = projectId, name = request.Name, slug = request.Slug } });
        });

        group.MapDelete("/{id:guid}", async (Guid id, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new DeleteProjectCommand(companyId, userId, id);
            var success = await mediator.Send(command);

            if (!success) throw new NotFoundException("Projeto não encontrado.", "project.not_found");

            return Results.Ok();
        });
    }
}

public record CreateProjectRequest(string Name, string Slug);
