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

public class ServerEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/servers").WithTags("Servers").RequireAuthorization();

        group.MapGet("/", async (int page = 1, int pageSize = 10, IMediator mediator = null!, HttpContext context = null!) =>
        {
            (page, pageSize) = PaginationHelper.Normalize(page, pageSize);
            var companyId = EndpointClaims.GetCompanyId(context);

            var query = new ListServersQuery(companyId, page, pageSize);
            var result = await mediator.Send(query);

            return Results.Ok(result);
        });
        group.MapPost("/", async (CreateServerRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new CreateServerCommand(companyId, userId, request.Name, request.Host, request.SshPort, request.SshUser, request.SshKey, request.SshPassword, request.ExpectedFingerprint, request.OperationId);
            var result = await mediator.Send(command);
            var location = $"/api/v1/servers/{result.ServerId}";
            var body = new { server = new { id = result.ServerId, name = request.Name }, bootstrap = new { operationId = result.OperationId, state = result.BootstrapState } };
            return result.BootstrapState == "completed" ? Results.Created(location, body) : Results.Accepted(location, body);
        });

        group.MapPost("/host-key", async (ServerHostKeyRequest request, IMediator mediator, HttpContext context, CancellationToken cancellationToken) =>
        {
            var query = new ProbeServerHostKeyQuery(EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context), request.Host, request.SshPort);
            return Results.Ok(await mediator.Send(query, cancellationToken));
        });

        group.MapGet("/{id:guid}/containers", async (Guid id, IMediator mediator, HttpContext context, CancellationToken cancellationToken) =>
        {
            var query = new DiscoverServerContainersQuery(EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context), id);
            return Results.Ok(await mediator.Send(query, cancellationToken));
        });

        group.MapPost("/{id:guid}/bootstrap/{operationId:guid}/reconcile", async (Guid id, Guid operationId, IMediator mediator, HttpContext context, CancellationToken cancellationToken) =>
        {
            var command = new ReconcileServerBootstrapCommand(EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context), id, operationId);
            return Results.Ok(await mediator.Send(command, cancellationToken));
        });

        group.MapPost("/{id:guid}/bootstrap/{operationId:guid}/resume", async (Guid id, Guid operationId, ResumeServerBootstrapRequest request, IMediator mediator, HttpContext context, CancellationToken cancellationToken) =>
        {
            var command = new ResumeServerBootstrapCommand(EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context), id, operationId, request.SshUser, request.SshKey, request.SshPassword);
            var result = await mediator.Send(command, cancellationToken);
            var body = new { server = new { id = result.ServerId }, bootstrap = new { operationId = result.OperationId, state = result.BootstrapState } };
            var location = $"/api/v1/servers/{result.ServerId}";
            return result.BootstrapState == "completed" ? Results.Ok(body) : Results.Accepted(location, body);
        });

        group.MapPost("/{id:guid}/bootstrap/{operationId:guid}/recover", async (Guid id, Guid operationId, ResumeServerBootstrapRequest request, IMediator mediator, HttpContext context, CancellationToken cancellationToken) =>
        {
            var command = new RecoverServerBootstrapCommand(EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context), id, operationId, request.SshUser, request.SshKey, request.SshPassword);
            return Results.Ok(await mediator.Send(command, cancellationToken));
        });

        group.MapPost("/{id}/test", async (Guid id, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);

            var command = new TestServerCommand(companyId, EndpointClaims.GetUserId(context), id);
            var result = await mediator.Send(command);

            return Results.Ok(result);
        });

        group.MapPost("/{id}/prepare", async (Guid id, PrepareServerRequest? request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);

            var command = new DunckOps.Application.Commands.ControlPlane.PrepareServerCommand(companyId, EndpointClaims.GetUserId(context), id, request?.StorageConfigId);
            var result = await mediator.Send(command);

            return Results.Ok(result);
        });

        group.MapPost("/{id}/verify-archive", async (Guid id, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);

            var command = new DunckOps.Application.Commands.ControlPlane.VerifyArchiveCommand(companyId, EndpointClaims.GetUserId(context), id);
            var result = await mediator.Send(command);

            return Results.Ok(result);
        });

        group.MapDelete("/{id:guid}", async (Guid id, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new DeleteServerCommand(companyId, userId, id);
            var success = await mediator.Send(command);

            if (!success) throw new NotFoundException("Servidor não encontrado.", "server.not_found");

            return Results.Ok();
        });
    }
}

public record CreateServerRequest(string Name, string Host, int SshPort, string SshUser, string? SshKey, string? SshPassword, string? ExpectedFingerprint = null, Guid? OperationId = null)
{
    public override string ToString() => nameof(CreateServerRequest);
}
public record ServerHostKeyRequest(string Host, int SshPort);
public record ResumeServerBootstrapRequest(string SshUser, string? SshKey, string? SshPassword)
{
    public override string ToString() => nameof(ResumeServerBootstrapRequest);
}
public record PrepareServerRequest(Guid? StorageConfigId);
