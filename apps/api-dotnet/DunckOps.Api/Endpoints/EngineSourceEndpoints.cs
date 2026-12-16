using System.Security.Cryptography;
using System.Text.Json;
using DunckOps.Application.Commands.EngineSources;
using MediatR;

namespace DunckOps.Api.Endpoints;

public sealed class EngineSourceEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/engine-sources").RequireAuthorization().RequireRateLimiting("sensitive").WithTags("EngineSources");
        group.MapGet("", async (IMediator mediator, HttpContext context, CancellationToken ct) =>
            Results.Ok(new { sources = await mediator.Send(new ListEngineSourcesQuery(EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context)), ct) }));
        group.MapPost("", async (IMediator mediator, HttpContext context, CancellationToken ct) =>
        {
            var body = await ReadAsync(context.Request, ct);
            if (!Fields(body, "projectId containerId engine scope databaseName name storageConfigId credentials serverId", "projectId containerId engine scope name"))
                return Results.BadRequest(new { code = "engine_source.invalid_request" });
            var result = await mediator.Send(new RegisterEngineSourceCommand(EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context),
                RequiredGuid(body, "projectId"), Text(body, "containerId"), Text(body, "engine"), Text(body, "scope"),
                body.TryGetProperty("databaseName", out _) ? Text(body, "databaseName") : "", Text(body, "name"),
                OptionalGuid(body, "storageConfigId"), body.TryGetProperty("credentials", out var credentials) ? credentials.Clone() : null,
                OptionalGuid(body, "serverId")), ct);
            return Results.Created($"/api/v1/engine-sources/{result.SourceId:D}", result);
        });
        group.MapPatch("/{sourceId:guid}", async (Guid sourceId, IMediator mediator, HttpContext context, CancellationToken ct) =>
        {
            var body = await ReadAsync(context.Request, ct);
            if (!Fields(body, "storageConfigId credentials", "") || body.EnumerateObject().Count() == 0)
                return Results.BadRequest(new { code = "engine_source.invalid_request" });
            return Results.Ok(await mediator.Send(new UpdateEngineSourceCommand(EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context),
                sourceId, body.TryGetProperty("storageConfigId", out _), OptionalGuid(body, "storageConfigId"),
                body.TryGetProperty("credentials", out var credentials), credentials.ValueKind == JsonValueKind.Undefined ? null : credentials.Clone()), ct));
        });
        foreach (var engine in new[] { "mysql", "mariadb" })
        {
            group.MapPost($"/{{sourceId:guid}}/{engine}/reconcile-absent-target", async (Guid sourceId, IMediator mediator, HttpContext context, CancellationToken ct) =>
            {
                await mediator.Send(new ReconcileMySqlTargetCommand(EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context), sourceId, engine), ct);
                return Results.NoContent();
            });
        }
        group.MapDelete("/{sourceId:guid}", async (Guid sourceId, IMediator mediator, HttpContext context, CancellationToken ct) =>
        {
            await mediator.Send(new DeactivateEngineSourceCommand(EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context), sourceId), ct);
            return Results.NoContent();
        });
    }

    private static async Task<JsonElement> ReadAsync(HttpRequest request, CancellationToken ct)
    {
        if (!request.HasJsonContentType() || request.ContentLength > 16384) throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Requisição inválida.", "Invalid request."));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        using var body = new MemoryStream();
        var buffer = new byte[4096];
        try
        {
            int count;
            while ((count = await request.Body.ReadAsync(buffer, deadline.Token)) != 0)
            {
                if (body.Length + count > 16384) throw new ArgumentException("Requisicao muito grande.");
                body.Write(buffer, 0, count);
            }
            using var doc = JsonDocument.Parse(body.GetBuffer().AsMemory(0, (int)body.Length), new JsonDocumentOptions { MaxDepth = 8 });
            if (!Unique(doc.RootElement)) throw new ArgumentException("Campos duplicados.");
            return doc.RootElement.Clone();
        }
        catch (JsonException) { throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("JSON inválido.", "Invalid JSON.")); }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer);
            CryptographicOperations.ZeroMemory(body.GetBuffer());
        }
    }

    private static bool Unique(JsonElement value) => value.ValueKind != JsonValueKind.Object ||
        value.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() == value.EnumerateObject().Count() && value.EnumerateObject().All(p => Unique(p.Value));
    private static bool Fields(JsonElement value, string allowed, string required) => value.ValueKind == JsonValueKind.Object &&
        value.EnumerateObject().All(p => allowed.Split(' ').Contains(p.Name, StringComparer.Ordinal)) &&
        required.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(p => value.TryGetProperty(p, out _));
    private static string Text(JsonElement value, string name) => value.GetProperty(name).ValueKind == JsonValueKind.String
        ? value.GetProperty(name).GetString()! : throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Campo textual inválido.", "Invalid text field."));
    private static Guid RequiredGuid(JsonElement value, string name) => value.GetProperty(name).ValueKind == JsonValueKind.String &&
        value.GetProperty(name).TryGetGuid(out var id) && id != Guid.Empty ? id : throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Identificador inválido.", "Invalid identifier."));
    private static Guid? OptionalGuid(JsonElement value, string name) => !value.TryGetProperty(name, out var field) || field.ValueKind == JsonValueKind.Null
        ? null : RequiredGuid(value, name);
}
