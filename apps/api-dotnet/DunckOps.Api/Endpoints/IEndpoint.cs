using Microsoft.AspNetCore.Routing;

namespace DunckOps.Api.Endpoints;

public interface IEndpoint
{
    void MapEndpoint(IEndpointRouteBuilder app);
}
