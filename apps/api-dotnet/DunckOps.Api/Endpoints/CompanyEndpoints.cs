using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using System;
using System.Threading.Tasks;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Api.Endpoints;

public class CompanyEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/companies").WithTags("Company").RequireAuthorization().DenyApiKeys();
        group.MapGet("/current/quota-usage", async (HttpContext context, IMediator mediator, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new DunckOps.Application.Queries.ControlPlane.GetCompanyQuotaUsageQuery(
                EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context)), ct)));

        group.MapGet("/current", async (HttpContext context, IApplicationDbContext dbContext) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var company = await dbContext.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == companyId);

            if (company == null) throw new NotFoundException(LocalizedText.Select("Empresa não encontrada.", "Company not found."), "company.not_found");

            return Results.Ok(new
            {
                company = new
                {
                    id = company.Id,
                    name = company.Name,
                    slug = company.Slug,
                    status = company.IsActive ? "active" : "inactive",
                    coolifyUrl = company.CoolifyUrl
                }
            });
        });

        group.MapPatch("/current", async (HttpContext context, IMediator mediator, UpdateCompanyRequest request) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);

            var command = new DunckOps.Application.Commands.Companies.UpdateCompanyCommand(
                companyId,
                EndpointClaims.GetUserId(context),
                request.Name,
                request.Slug,
                request.CoolifyUrl,
                request.CoolifyApiKey
            );

            var result = await mediator.Send(command);

            return Results.Ok(new { company = result });
        });

        group.MapGet("/current/coolify/databases", async (HttpContext context) =>
        {
            // Placeholder: integrate with actual Coolify proxy/client
            return Results.Ok(new { databases = new object[] { } });
        });

        // Members Endpoints
        group.MapGet("/{companyId}/members", async (Guid companyId, HttpContext context, MediatR.IMediator mediator) =>
        {
            var userId = EndpointClaims.GetUserId(context);
            var result = await mediator.Send(new DunckOps.Application.Queries.Companies.ListMembersQuery(companyId, userId));
            return Results.Ok(new { members = result });
        });

        group.MapPost("/{companyId}/members", async (Guid companyId, HttpContext context, MediatR.IMediator mediator, AddMemberRequest body) =>
        {
            if (body.CompanyId.HasValue && body.CompanyId.Value != companyId)
                throw new ArgumentException(LocalizedText.Select("CompanyId do corpo deve corresponder à empresa da rota.", "CompanyId in the body must match the company in the route."));

            var userId = EndpointClaims.GetUserId(context);
            var cmd = new DunckOps.Application.Commands.Companies.AddMemberCommand(
                companyId, userId, body.Name, body.Email, body.Password, body.Role, body.AccessScope, body.DatabaseIds, body.Permissions,
                context.Connection.RemoteIpAddress?.ToString(), context.Request.Headers.UserAgent.ToString());

            var result = await mediator.Send(cmd);
            return Results.Ok(new { id = result.MemberId });
        });

        group.MapPut("/{companyId}/members/{targetUserId}", async (Guid companyId, Guid targetUserId, HttpContext context, MediatR.IMediator mediator, UpdateMemberRequest body) =>
        {
            var userId = EndpointClaims.GetUserId(context);
            var cmd = new DunckOps.Application.Commands.Companies.UpdateMemberCommand(
                companyId, userId, targetUserId, body.Name, body.Email, body.Role, body.AccessScope, body.DatabaseIds, body.Permissions,
                context.Connection.RemoteIpAddress?.ToString(), context.Request.Headers.UserAgent.ToString());

            await mediator.Send(cmd);
            return Results.Ok();
        });

        group.MapPut("/{companyId}/members/{targetUserId}/password", async (Guid companyId, Guid targetUserId, HttpContext context, MediatR.IMediator mediator, ChangeMemberPasswordRequest body) =>
        {
            var userId = EndpointClaims.GetUserId(context);
            var cmd = new DunckOps.Application.Commands.Companies.ChangeMemberPasswordCommand(
                companyId, userId, targetUserId, body.NewPassword,
                context.Connection.RemoteIpAddress?.ToString(), context.Request.Headers.UserAgent.ToString());

            await mediator.Send(cmd);
            return Results.Ok();
        });

        group.MapDelete("/{companyId}/members/{targetUserId}", async (Guid companyId, Guid targetUserId, HttpContext context, MediatR.IMediator mediator) =>
        {
            var userId = EndpointClaims.GetUserId(context);
            var cmd = new DunckOps.Application.Commands.Companies.RemoveMemberCommand(
                companyId, userId, targetUserId,
                context.Connection.RemoteIpAddress?.ToString(), context.Request.Headers.UserAgent.ToString());

            await mediator.Send(cmd);
            return Results.Ok();
        });
    }
}

public record AddMemberRequest(string Name, string Email, string Password, string Role, string AccessScope, System.Collections.Generic.List<Guid>? DatabaseIds, Guid? CompanyId = null, string[]? Permissions = null);
public record UpdateCompanyRequest(string? Name, string? Slug, string? CoolifyUrl, string? CoolifyApiKey);
public record UpdateMemberRequest(string? Name, string? Email, string Role, string AccessScope, System.Collections.Generic.List<Guid>? DatabaseIds, string[]? Permissions = null);
public record ChangeMemberPasswordRequest(string NewPassword);
