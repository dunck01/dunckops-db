using DunckOps.Application.Commands.SqlClient;
using DunckOps.Application.Queries.SqlClient;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DunckOps.Api.Endpoints;

public class SqlClientEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").WithTags("SqlClient").RequireAuthorization();

        group.MapGet("/databases/{id}/schema", async (Guid id, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new GetDatabaseSchemaQuery(companyId, userId, id);
            var result = await mediator.Send(query);

            return Results.Ok(new { schema = result.Schema });
        });

        group.MapPost("/databases/{id}/query", async (Guid id, ExecuteSqlRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);
            var command = new ExecuteSqlCommand(
                companyId,
                userId,
                id,
                request.Query,
                request.ReadOnly,
                request.MaxRows,
                context.Connection.RemoteIpAddress?.ToString(),
                context.Request.Headers.UserAgent.ToString());
            var result = await mediator.Send(command);

            return Results.Ok(new
            {
                rows = result.Rows,
                rowCount = result.RowCount,
                fields = result.Fields,
                truncated = result.Truncated
            });
        });

        group.MapPost("/databases/{id}/table-rows/update", async (Guid id, UpdateTableRowRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);
            var command = new MutateTableRowCommand(companyId, userId, id, "update", request.Schema, request.Table, request.Key, request.Changes, context.Connection.RemoteIpAddress?.ToString(), context.Request.Headers.UserAgent.ToString());
            var result = await mediator.Send(command);

            return Results.Ok(new { affectedRows = result.AffectedRows });
        });

        group.MapPost("/databases/{id}/table-rows/insert", async (Guid id, InsertTableRowRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);
            var command = new MutateTableRowCommand(companyId, userId, id, "insert", request.Schema, request.Table, new Dictionary<string, object?>(), request.Values, context.Connection.RemoteIpAddress?.ToString(), context.Request.Headers.UserAgent.ToString());
            var result = await mediator.Send(command);

            return Results.Ok(new { affectedRows = result.AffectedRows });
        });

        group.MapPost("/databases/{id}/table-rows/delete", async (Guid id, TableRowKeyRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);
            var command = new MutateTableRowCommand(companyId, userId, id, "delete", request.Schema, request.Table, request.Key, new Dictionary<string, object?>(), context.Connection.RemoteIpAddress?.ToString(), context.Request.Headers.UserAgent.ToString());
            var result = await mediator.Send(command);

            return Results.Ok(new { affectedRows = result.AffectedRows });
        });

        group.MapPost("/databases/{id}/table-rows/duplicate", async (Guid id, TableRowKeyRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);
            var command = new MutateTableRowCommand(companyId, userId, id, "duplicate", request.Schema, request.Table, request.Key, new Dictionary<string, object?>(), context.Connection.RemoteIpAddress?.ToString(), context.Request.Headers.UserAgent.ToString());
            var result = await mediator.Send(command);

            return Results.Ok(new { affectedRows = result.AffectedRows });
        });
    }
}

public record ExecuteSqlRequest(string Query, bool ReadOnly, int? MaxRows);
public record UpdateTableRowRequest(string Schema, string Table, Dictionary<string, object?> Key, Dictionary<string, object?> Changes);
public record InsertTableRowRequest(string Schema, string Table, Dictionary<string, object?> Values);
public record TableRowKeyRequest(string Schema, string Table, Dictionary<string, object?> Key);
