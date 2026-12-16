using System.Linq;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Commands.Identity;
using DunckOps.Application.Queries.Identity;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DunckOps.Api.Endpoints;

public class UserEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").WithTags("Users").RequireAuthorization().DenyApiKeys();

        group.MapGet("/companies/current/members", async (int page = 1, int pageSize = 10, IMediator mediator = null!, HttpContext context = null!) =>
        {
            (page, pageSize) = PaginationHelper.Normalize(page, pageSize);
            var companyId = EndpointClaims.GetCompanyId(context);
            var actorUserId = EndpointClaims.GetUserId(context);

            var query = new ListCompanyMembersQuery(companyId, actorUserId, page, pageSize);
            var result = await mediator.Send(query);

            return Results.Ok(result);
        });

        group.MapPost("/companies/current/members", async (CreateCompanyMemberRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var actorUserId = EndpointClaims.GetUserId(context);

            var command = new DunckOps.Application.Commands.Companies.AddMemberCommand(
                companyId,
                actorUserId,
                request.Name,
                request.Email,
                request.Password,
                request.Role,
                request.AccessScope,
                request.DatabaseIds,
                request.Permissions,
                context.Connection.RemoteIpAddress?.ToString(),
                context.Request.Headers.UserAgent.ToString());
            var result = await mediator.Send(command);
            var memberId = result.MemberId;

            return Results.Created($"/api/v1/companies/current/members/{memberId}", new { success = true, memberId });
        });

        group.MapPatch("/companies/current/members/{id}", async (Guid id, UpdateCompanyMemberRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var actorUserId = EndpointClaims.GetUserId(context);

            var command = new UpdateCompanyMemberCommand(
                companyId,
                actorUserId,
                id,
                request.Name,
                request.Role,
                request.AccessScope,
                request.Status,
                context.Connection.RemoteIpAddress?.ToString(),
                context.Request.Headers.UserAgent.ToString());
            await mediator.Send(command);

            return Results.Ok(new { success = true });
        });

        group.MapGet("/users/{id}/database-access", async (Guid id, int page = 1, int pageSize = 10, IMediator mediator = null!, HttpContext context = null!) =>
        {
            (page, pageSize) = PaginationHelper.Normalize(page, pageSize);
            var companyId = EndpointClaims.GetCompanyId(context);
            var actorUserId = EndpointClaims.GetUserId(context);

            var query = new GetUserDatabaseAccessQuery(companyId, actorUserId, id, page, pageSize);
            var result = await mediator.Send(query);

            return Results.Ok(result);
        });

        group.MapPut("/users/{id}/database-access", async (Guid id, UpdateUserDatabaseAccessRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var actorUserId = EndpointClaims.GetUserId(context);

            var command = new UpdateUserDatabaseAccessCommand(
                companyId,
                actorUserId,
                id,
                request.DatabaseAccess,
                context.Connection.RemoteIpAddress?.ToString(),
                context.Request.Headers.UserAgent.ToString());
            await mediator.Send(command);

            return Results.Ok(new { ok = true });
        });
    }
}

public record CreateCompanyMemberRequest(
    string Name,
    string Email,
    string Password,
    string Role,
    string AccessScope,
    System.Collections.Generic.List<System.Guid>? DatabaseIds = null,
    string[]? Permissions = null);
public record UpdateCompanyMemberRequest(string? Name, string? Role, string? AccessScope, string? Status);
public record UpdateUserDatabaseAccessRequest(System.Collections.Generic.List<DatabaseAccessInput> DatabaseAccess);
