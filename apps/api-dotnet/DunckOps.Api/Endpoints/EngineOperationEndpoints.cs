using System.Text.Json;
using DunckOps.Application.Commands.EngineOperations;
using MediatR;

namespace DunckOps.Api.Endpoints;

public sealed class EngineOperationEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/engine-operations").RequireAuthorization()
            .RequireRateLimiting("sensitive").WithTags("EngineOperations");
        group.MapGet("/capabilities", async (IMediator mediator, HttpContext context, CancellationToken ct) =>
            Results.Ok(new { engines = await mediator.Send(new GetEngineOperationCapabilitiesQuery(
                EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context)), ct) }));
        group.MapGet("/sources", async (IMediator mediator, HttpContext context, CancellationToken ct) =>
            Results.Ok(new { sources = await mediator.Send(new GetEngineOperationSourcesQuery(
                EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context)), ct) }));
        group.MapPost("/{engine}/{operation}", async (string engine, string operation, HttpContext context, IMediator mediator, CancellationToken ct) =>
        {
            var company = EndpointClaims.GetCompanyId(context);
            var user = EndpointClaims.GetUserId(context);
            if (!DunckOps.Application.Interfaces.EngineOperationRegistry.Known(engine, operation))
                return Results.Json(new { code = "engine_operation.invalid_operation" }, statusCode: 400);
            var http = context.Request;
            if (http.ContentLength > 65536)
                return Results.Json(new { code = "engine_operation.request_too_large" }, statusCode: 413);
            if (!http.HasJsonContentType())
                return Results.Json(new { code = "engine_operation.invalid_request" }, statusCode: 400);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            using var body = new MemoryStream();
            var buffer = new byte[4096];
            try
            {
                int count;
                while ((count = await http.Body.ReadAsync(buffer, deadline.Token)) != 0)
                {
                    if (body.Length + count > 65536)
                        return Results.Json(new { code = "engine_operation.request_too_large" }, statusCode: 413);
                    body.Write(buffer, 0, count);
                }
                using var doc = JsonDocument.Parse(body.GetBuffer().AsMemory(0, (int)body.Length), new JsonDocumentOptions { MaxDepth = 32 });
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 1 ||
                    !root.TryGetProperty("parameters", out var parameters) || parameters.ValueKind != JsonValueKind.Object || !Unique(root))
                    return Results.Json(new { code = "engine_operation.invalid_request" }, statusCode: 400);
                var response = await mediator.Send(new ExecuteEngineOperationCommand(company, user, engine, operation, parameters.Clone()), ct);
                return Results.Json(response.Result, statusCode: response.StatusCode);
            }
            catch (Exception ex) when (ex is JsonException or IOException || ex is OperationCanceledException && !ct.IsCancellationRequested)
            {
                return Results.Json(new { code = "engine_operation.invalid_request" }, statusCode: 400);
            }
            finally
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(buffer);
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(body.GetBuffer());
            }
        });
    }

    private static bool Unique(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array) return element.EnumerateArray().All(Unique);
        if (element.ValueKind != JsonValueKind.Object) return true;
        var names = new HashSet<string>(StringComparer.Ordinal);
        return element.EnumerateObject().All(p => names.Add(p.Name) && Unique(p.Value));
    }
}
