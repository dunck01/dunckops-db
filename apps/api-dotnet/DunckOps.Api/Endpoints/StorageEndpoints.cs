using System.Linq;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Commands.ControlPlane;
using DunckOps.Application.Queries.ControlPlane;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DunckOps.Api.Endpoints;

public class StorageEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/storage-configs").WithTags("Storage").RequireAuthorization();

        group.MapGet("/", async (IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);

            var query = new ListStorageConfigsQuery(companyId);
            var result = await mediator.Send(query);

            return Results.Ok(result);
        });

        var projectGroup = app.MapGroup("/api/v1/projects/{projectId:guid}").WithTags("Storage").RequireAuthorization();

        projectGroup.MapGet("/storage", async (Guid projectId, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);

            var query = new ListStorageConfigsQuery(companyId);
            var result = await mediator.Send(query);
            var filtered = result.StorageConfigs.Where(sc => sc.ProjectId == projectId).ToList();

            return Results.Ok(new ListStorageConfigsResultDto(filtered));
        });

        projectGroup.MapPost("/storage", async (Guid projectId, CreateStorageConfigRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new CreateStorageConfigCommand(
                companyId, userId, projectId, request.Name, request.Provider,
                request.Endpoint, request.Bucket, request.Region, request.Prefix,
                request.AccessKeyId, request.SecretAccessKey, request.ReplicationStorageConfigId, request.HostKeyFingerprint);

            var id = await mediator.Send(command);
            return Results.Created($"/api/v1/storage-configs/{id}", new { id });
        });

        var storageItemGroup = app.MapGroup("/api/v1/storage").WithTags("Storage").RequireAuthorization();

        storageItemGroup.MapGet("/{id:guid}/buckets", async (Guid id, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new ListStorageBucketsQuery(companyId, userId, id);
            var result = await mediator.Send(query);

            return Results.Ok(result);
        });

        storageItemGroup.MapGet("/{id:guid}/buckets/{bucketName}/folders", async (Guid id, string bucketName, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new ListStorageBucketFoldersQuery(companyId, userId, id, bucketName);
            var result = await mediator.Send(query);

            return Results.Ok(result);
        });

        storageItemGroup.MapPost("/{id:guid}/test", async (Guid id, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new TestStorageConfigCommand(companyId, userId, id);
            var result = await mediator.Send(command);
            return Results.Ok(new { storageConfig = result, result = new { status = result.Status, operations = new object[] { } } });
        });

        storageItemGroup.MapDelete("/{id:guid}", async (Guid id, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new DeleteStorageConfigCommand(companyId, userId, id);
            var success = await mediator.Send(command);
            if (!success) throw new NotFoundException("Configuração de storage não encontrada.", "storage_config.not_found");

            return Results.Ok();
        });

        storageItemGroup.MapPut("/{id:guid}", async (Guid id, UpdateStorageConfigRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new UpdateStorageConfigCommand(
                companyId, userId, id, request.Name, request.Provider,
                request.Endpoint, request.Bucket, request.Region, request.Prefix,
                request.AccessKeyId, request.SecretAccessKey, request.ReplicationStorageConfigId, request.HostKeyFingerprint);

            var success = await mediator.Send(command);
            if (!success) throw new NotFoundException("Configuração de storage não encontrada.", "storage_config.not_found");

            return Results.Ok();
        });
    }
}

public record CreateStorageConfigRequest(
    string Name,
    string Provider,
    string Endpoint,
    string Bucket,
    string? Region,
    string? Prefix,
    string AccessKeyId,
    string SecretAccessKey,
    Guid? ReplicationStorageConfigId = null,
    string? HostKeyFingerprint = null);

public record UpdateStorageConfigRequest(
    string Name,
    string Provider,
    string Endpoint,
    string Bucket,
    string? Region,
    string? Prefix,
    string AccessKeyId,
    string SecretAccessKey,
    Guid? ReplicationStorageConfigId = null,
    string? HostKeyFingerprint = null);
