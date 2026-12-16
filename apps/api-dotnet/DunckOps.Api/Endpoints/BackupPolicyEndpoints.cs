using System;
using System.Linq;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Commands.BackupPolicies;
using DunckOps.Application.Queries.BackupPolicies;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Api.Endpoints;

public class BackupPolicyEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").WithTags("BackupPolicies").RequireAuthorization();

        group.MapGet("/backup-policies", async (IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new ListBackupPoliciesQuery(companyId, userId);
            var result = await mediator.Send(query);

            return Results.Ok(new { backupPolicies = result });
        });

        group.MapGet("/backup-policies/summary", async (IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new GetBackupPoliciesSummaryQuery(companyId, userId);
            var result = await mediator.Send(query);

            return Results.Ok(result);
        });

        group.MapGet("/databases/{id:guid}/backup-policy", async (Guid id, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new GetDatabaseBackupPolicyQuery(companyId, userId, id);
            var result = await mediator.Send(query);

            return Results.Ok(new { backupPolicy = result });
        });

        group.MapPost("/backup-policies", async (CreateBackupPolicyRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new CreateBackupPolicyCommand(
                companyId,
                userId,
                request.Schedule,
                request.RetentionMode,
                request.RetentionValue,
                request.PitrEnabled,
                request.WalIntervalSeconds,
                request.AutoHealOnValidationFailure,
                request.ProjectId,
                request.DatabaseInstanceId
            );
            var policyId = await mediator.Send(command);

            return Results.Created($"/api/v1/backup-policies/{policyId}", new { id = policyId });
        });

        group.MapPut("/backup-policies/{id:guid}", async (Guid id, UpdateBackupPolicyRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new UpdateBackupPolicyCommand(
                companyId,
                userId,
                id,
                request.Schedule,
                request.RetentionMode,
                request.RetentionValue,
                request.PitrEnabled,
                request.WalIntervalSeconds,
                request.AutoHealOnValidationFailure,
                request.ProjectId,
                request.DatabaseInstanceId,
                request.GfsDaily,
                request.GfsWeekly,
                request.GfsMonthly,
                request.GfsHourly,
                request.GfsYearly,
                request.MaxBackupMiB
            );
            var result = await mediator.Send(command);

            if (result == null || !result.Success) throw new NotFoundException(LocalizedText.Select("Política de backup não encontrada.", "Backup policy not found."), "backup_policy.not_found");

            return Results.Ok(new { success = true });
        });
    }
}

public record CreateBackupPolicyRequest(
    string Schedule,
    string RetentionMode,
    int RetentionValue,
    bool PitrEnabled,
    int WalIntervalSeconds,
    bool AutoHealOnValidationFailure,
    Guid? ProjectId,
    Guid? DatabaseInstanceId
);

public record UpdateBackupPolicyRequest(
    string Schedule,
    string RetentionMode,
    int RetentionValue,
    bool PitrEnabled,
    int WalIntervalSeconds,
    bool AutoHealOnValidationFailure,
    Guid? ProjectId,
    Guid? DatabaseInstanceId,
    int? GfsDaily = null,
    int? GfsWeekly = null,
    int? GfsMonthly = null,
    int? GfsHourly = null,
    int? GfsYearly = null,
    int? MaxBackupMiB = null
);
