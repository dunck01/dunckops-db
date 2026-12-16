using System;
using System.Linq;
using DunckOps.Application.Commands.ControlPlane;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Queries.Auth;
using DunckOps.Application.Queries.Companies;
using DunckOps.Application.Queries.ControlPlane;
using DunckOps.Application.Queries.Metrics;
using DunckOps.Infrastructure.Runners;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Api.Endpoints;

public class OperationalEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").WithTags("Operational").RequireAuthorization();

        group.MapGet("/dashboard", async (IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new GetDashboardQuery(companyId, userId);
            var result = await mediator.Send(query);

            return Results.Ok(result);
        });

        group.MapGet("/onboarding-summary", async (IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new GetOperationalOnboardingSummaryQuery(companyId, userId);
            var result = await mediator.Send(query);

            return Results.Ok(result);
        });

        group.MapGet("/host-metrics", async (IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);

            var query = new GetHostMetricsQuery(companyId);
            var result = await mediator.Send(query);

            return Results.Ok(new
            {
                latest = result.Latest,
                history = result.History
            });
        });

        group.MapGet("/docker/containers", async (bool? all, IMediator mediator, IDockerAgentRunner dockerRunner, HttpContext context, CancellationToken cancellationToken) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);
            await AssertCompanyAdminOrOwner(mediator, companyId, userId, cancellationToken);
            var containers = await dockerRunner.ListContainersAsync(all ?? false, cancellationToken);
            return Results.Ok(new { containers });
        });

        group.MapGet("/local-environment", async (IMediator mediator) =>
        {
            var result = await mediator.Send(new GetLocalEnvironmentStatusQuery());
            return Results.Ok(result);
        });

        group.MapPost("/local-environment/use-demo", async (IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var result = await mediator.Send(new UseLocalDemoEnvironmentCommand(companyId, userId));
            return Results.Ok(result);
        });

        group.MapPost("/local-environment/demo-fixture", async (IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);
            var demo = await mediator.Send(new UseLocalDemoEnvironmentCommand(companyId, userId));
            var fixture = await mediator.Send(new SeedLocalDemoFixtureCommand(
                companyId,
                userId,
                demo.ProjectId,
                demo.StorageConfigId,
                demo.DatabaseInstanceId));
            return Results.Ok(new { demo, fixture });
        });

        group.MapGet("/operational/diagnostics/logs", async (IMediator mediator, HttpContext context, int? maxLines, CancellationToken cancellationToken) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);
            await AssertCompanyAdminOrOwner(mediator, companyId, userId, cancellationToken);
            var query = new GetSanitizedLogsQuery(maxLines ?? 1000);
            var result = await mediator.Send(query, cancellationToken);
            if (!result.Found)
            {
                return Results.BadRequest(new { message = result.ErrorMessage });
            }

            var bytes = System.Text.Encoding.UTF8.GetBytes(result.Logs);
            return Results.File(bytes, "text/plain", "dunckops-diagnostics.log");
        });
    }

    private static async Task AssertCompanyAdminOrOwner(IMediator mediator, Guid companyId, Guid userId, CancellationToken cancellationToken)
    {
        var query = new CheckCompanyRoleQuery(companyId, userId);
        var role = await mediator.Send(query, cancellationToken);
        if (role != "admin" && role != "owner")
        {
            throw new ForbiddenException(LocalizedText.Select("Acesso restrito a administradores ou proprietários.", "Access restricted to administrators or owners."), "operational.admin_required");
        }
    }
}

