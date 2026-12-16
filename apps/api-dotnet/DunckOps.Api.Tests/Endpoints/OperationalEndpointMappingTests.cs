using DunckOps.Api.Endpoints;
using DunckOps.Application;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Xunit;

namespace DunckOps.Api.Tests.Endpoints;

public class OperationalEndpointMappingTests
{
    [Theory]
    [InlineData(typeof(BackupEndpoints), "/api/v1/databases/{id:guid}/backups", "POST")]
    [InlineData(typeof(BackupEndpoints), "/api/v1/backups/{id:guid}", "DELETE")]
    [InlineData(typeof(RestoreEndpoints), "/api/v1/databases/{id}/validate-restore", "POST")]
    [InlineData(typeof(RestoreEndpoints), "/api/v1/databases/{id:guid}/restore-jobs", "POST")]
    public void OperationalMutation_IsMappedAndRequiresAuthorization(Type endpointType, string route, string method)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddApplication();
        var app = builder.Build();
        ((IEndpoint)Activator.CreateInstance(endpointType)!).MapEndpoint(app);

        var endpoint = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .SingleOrDefault(candidate => candidate is RouteEndpoint routeEndpoint &&
                routeEndpoint.RoutePattern.RawText == route &&
                candidate.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains(method) == true);

        endpoint.Should().NotBeNull();
        endpoint!.Metadata.GetMetadata<IAuthorizeData>().Should().NotBeNull();
    }
}
