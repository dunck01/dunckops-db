using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Queries.Admin;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using System.Threading.Tasks;

namespace DunckOps.Api.Endpoints;

public class AdminEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/admin").DenyApiKeys()
            .WithTags("Admin")
            .RequireAuthorization("RequireSystemAdmin");

        group.MapGet("/companies", async (int page = 1, int pageSize = 10, IMediator mediator = null!) =>
        {
            (page, pageSize) = PaginationHelper.Normalize(page, pageSize);
            var result = await mediator.Send(new ListCompaniesAdminQuery(page, pageSize));
            return Results.Ok(result);
        });

        group.MapPost("/rotate-master-key", async (RotateMasterKeyRequest request, IMediator mediator) =>
        {
            var result = await mediator.Send(new DunckOps.Application.Commands.Admin.RotateMasterKeyCommand(request.OldKey, request.NewKey));
            return Results.Ok(new { success = result, message = "Secrets re-encrypted successfully." });
        });

    }
}

public record RotateMasterKeyRequest(string OldKey, string NewKey);
