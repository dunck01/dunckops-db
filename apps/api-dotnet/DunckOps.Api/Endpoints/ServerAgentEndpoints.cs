using System.Security.Cryptography;
using System.Text.Json;
using DunckOps.Application.Commands.ControlPlane;
using DunckOps.Application.Queries.ControlPlane;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace DunckOps.Api.Endpoints;

public sealed class ServerAgentEndpoints : IEndpoint
{
    public sealed record WorkflowPlanRequest(string Kind = "configure", bool InstallDocker = false, bool DownloadImage = false);
    public sealed record RelocateTransportRequest(string Host, int Port);
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/servers/{id:guid}/agent").WithTags("Servers").RequireAuthorization().RequireRateLimiting("sensitive");
        group.MapGet("/artifact", async (Guid id, IMediator mediator, HttpContext http, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new ManageAgentArtifactCommand(EndpointClaims.GetCompanyId(http), EndpointClaims.GetUserId(http), id, false), ct)));
        group.MapPost("/artifact", async (Guid id, IMediator mediator, HttpContext http, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new ManageAgentArtifactCommand(EndpointClaims.GetCompanyId(http), EndpointClaims.GetUserId(http), id, true, http.Request.Body), ct)))
            .WithMetadata(new RequestSizeLimitAttribute(2147483648L));

        group.MapGet("/workflow", async (Guid id, IMediator mediator, HttpContext context, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new GetServerAgentWorkflowQuery(EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context), id), ct)));
        group.MapPost("/workflow/diagnose", async (Guid id, IMediator mediator, HttpContext context, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new ManageServerAgentWorkflowCommand(EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context), id, "diagnose"), ct)));
        group.MapPost("/workflow/plan", async (Guid id, WorkflowPlanRequest request, IMediator mediator, HttpContext context, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new ManageServerAgentWorkflowCommand(EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context), id,
                "plan", Kind: request.Kind, InstallDocker: request.InstallDocker, DownloadImage: request.DownloadImage), ct)))
            .WithMetadata(new RequestSizeLimitAttribute(2048));
        group.MapPost("/workflow/{workflowId:guid}/cancel", async (Guid id, Guid workflowId, IMediator mediator, HttpContext context, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new ManageServerAgentWorkflowCommand(EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context), id, "cancel", workflowId), ct)));
        foreach (var workflowAction in new[] { "execute", "observe", "continue" })
        {
            var action = workflowAction;
            group.MapPost("/workflow/{workflowId:guid}/{planHash}/" + action,
                async (Guid id, Guid workflowId, string planHash, IMediator mediator, HttpContext context, CancellationToken ct) =>
                {
                    var access = await ReadRootAccessAsync(context.Request, ct, allowEmpty: true);
                    try
                    {
                        return Results.Ok(await mediator.Send(new ManageServerAgentWorkflowCommand(EndpointClaims.GetCompanyId(context),
                            EndpointClaims.GetUserId(context), id, action, workflowId, planHash, UseSavedSshAccess: access.UseSavedSshAccess,
                            RootPrivateKey: access.PrivateKey, RootPassword: access.Password), ct));
                    }
                    finally { access.Clear(); }
                }).WithMetadata(new RequestSizeLimitAttribute(40960));
        }

        group.MapPost("/transport", async (Guid id, RelocateTransportRequest request, IMediator mediator, HttpContext context, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new RelocateServerAgentTransportCommand(EndpointClaims.GetCompanyId(context),
                EndpointClaims.GetUserId(context), id, request.Host, request.Port), ct)))
            .WithMetadata(new RequestSizeLimitAttribute(2048));

        group.MapGet("/", async (Guid id, IMediator mediator, HttpContext context, CancellationToken cancellationToken) =>
            Results.Ok(await mediator.Send(new GetServerAgentStatusQuery(EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context), id), cancellationToken)));

        group.MapPost("/reservations/{operationId:guid}", async (Guid id, Guid operationId, IMediator mediator, HttpContext context, CancellationToken cancellationToken) =>
            Results.Ok(await mediator.Send(new ReserveServerAgentCommand(EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context), id, operationId), cancellationToken)));

        group.MapPost("/{bindingId:guid}/attempts/{attemptId:guid}", async (Guid id, Guid bindingId, Guid attemptId, IMediator mediator, HttpContext context, CancellationToken cancellationToken) =>
            Results.Ok(await mediator.Send(new ReserveServerAgentPreparationCommand(EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context), id, bindingId, attemptId), cancellationToken)));

        group.MapGet("/{bindingId:guid}/attempts/{attemptId:guid}/access", async (Guid id, Guid bindingId, Guid attemptId,
            IMediator mediator, HttpContext context, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new CheckServerAgentSavedAccessQuery(EndpointClaims.GetCompanyId(context),
                EndpointClaims.GetUserId(context), id, bindingId, attemptId), ct)));

        foreach (var observeOnly in new[] { false, true })
        {
            var observe = observeOnly;
            group.MapPost("/{bindingId:guid}/attempts/{attemptId:guid}/ledger/" + (observe ? "confirm" : "reconcile"),
                async (Guid id, Guid bindingId, Guid attemptId, IMediator mediator, HttpContext context, CancellationToken ct) =>
                {
                    var access = await ReadRootAccessAsync(context.Request, ct);
                    try
                    {
                        return Results.Ok(await mediator.Send(new ReconcileServerAgentLedgerCommand(EndpointClaims.GetCompanyId(context),
                            EndpointClaims.GetUserId(context), id, bindingId, attemptId, access.PrivateKey, access.Password,
                            access.UseSavedSshAccess, observe), ct));
                    }
                    finally { access.Clear(); }
                }).WithMetadata(new RequestSizeLimitAttribute(40960));
        }

        group.MapPost("/{bindingId:guid}/attempts/{attemptId:guid}/runtime", async (Guid id, Guid bindingId, Guid attemptId, IMediator mediator, HttpContext context, CancellationToken cancellationToken) =>
        {
            var access = await ReadRootAccessAsync(context.Request, cancellationToken);
            try
            {
                return Results.Ok(await mediator.Send(new InstallServerRuntimeCommand(EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context),
                    id, bindingId, attemptId, access.PrivateKey, access.Password, access.UseSavedSshAccess), cancellationToken));
            }
            finally { access.Clear(); }
        }).WithMetadata(new RequestSizeLimitAttribute(40960));

        group.MapPost("/{bindingId:guid}/attempts/{attemptId:guid}/inspect", async (Guid id, Guid bindingId, Guid attemptId, IMediator mediator, HttpContext context, CancellationToken cancellationToken) =>
        {
            var status = await mediator.Send(new InspectServerAgentPreparationCommand(EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context), id, bindingId, attemptId), cancellationToken);
            return Results.Ok(new { status = status.ToString() });
        });

        group.MapPost("/{bindingId:guid}/attempts/{attemptId:guid}/ledger", async (Guid id, Guid bindingId, Guid attemptId, IMediator mediator, HttpContext context, CancellationToken cancellationToken) =>
        {
            var access = await ReadRootAccessAsync(context.Request, cancellationToken);
            try
            {
                return Results.Ok(await mediator.Send(new InitializeServerAgentLedgerCommand(EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context),
                    id, bindingId, attemptId, access.PrivateKey, access.Password, access.UseSavedSshAccess), cancellationToken));
            }
            finally { access.Clear(); }
        }).WithMetadata(new RequestSizeLimitAttribute(40960));

        group.MapPost("/{bindingId:guid}/attempts/{attemptId:guid}/credential", async (Guid id, Guid bindingId, Guid attemptId, IMediator mediator, HttpContext context, CancellationToken cancellationToken) =>
        {
            var access = await ReadRootAccessAsync(context.Request, cancellationToken);
            try
            {
                return Results.Ok(await mediator.Send(new StageServerAgentCredentialCommand(EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context),
                    id, bindingId, attemptId, access.PrivateKey, access.Password, access.UseSavedSshAccess), cancellationToken));
            }
            finally { access.Clear(); }
        }).WithMetadata(new RequestSizeLimitAttribute(40960));

        group.MapPost("/{bindingId:guid}/attempts/{attemptId:guid}/reconcile", async (Guid id, Guid bindingId, Guid attemptId, IMediator mediator, HttpContext context, CancellationToken cancellationToken) =>
        {
            var access = await ReadRootAccessAsync(context.Request, cancellationToken);
            try
            {
                return Results.Ok(await mediator.Send(new ReconcileServerAgentLaunchCommand(EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context),
                    id, bindingId, attemptId, access.PrivateKey, access.Password, access.UseSavedSshAccess), cancellationToken));
            }
            finally { access.Clear(); }
        }).WithMetadata(new RequestSizeLimitAttribute(40960));

        group.MapPost("/{bindingId:guid}/attempts/{attemptId:guid}/launch", async (Guid id, Guid bindingId, Guid attemptId, IMediator mediator, HttpContext context, CancellationToken cancellationToken) =>
        {
            var access = await ReadRootAccessAsync(context.Request, cancellationToken);
            try
            {
                return Results.Ok(await mediator.Send(new LaunchServerAgentCommand(EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context),
                    id, bindingId, attemptId, access.PrivateKey, access.Password, access.UseSavedSshAccess), cancellationToken));
            }
            finally { access.Clear(); }
        }).WithMetadata(new RequestSizeLimitAttribute(40960));

        group.MapPost("/{bindingId:guid}/attempts/{attemptId:guid}/activate", async (Guid id, Guid bindingId, Guid attemptId, IMediator mediator, HttpContext context, CancellationToken cancellationToken) =>
            Results.Ok(await mediator.Send(new ActivateServerAgentBindingCommand(EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context), id, bindingId, attemptId), cancellationToken)));
    }

    private static async Task<RootAccess> ReadRootAccessAsync(HttpRequest request, CancellationToken cancellationToken, bool allowEmpty = false)
    {
        if (!request.HasJsonContentType() || request.ContentLength > 40960) throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Requisição inválida.", "Invalid request."));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        using var body = new MemoryStream();
        var buffer = new byte[4096];
        try
        {
            int count;
            while ((count = await request.Body.ReadAsync(buffer, deadline.Token)) != 0)
            {
                if (body.Length + count > 40960) throw new ArgumentException("Requisicao muito grande.");
                body.Write(buffer, 0, count);
            }
            using var doc = JsonDocument.Parse(body.GetBuffer().AsMemory(0, (int)body.Length), new JsonDocumentOptions { MaxDepth = 4 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != root.EnumerateObject().Count())
                throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Requisição inválida.", "Invalid request."));
            if (root.EnumerateObject().Any(p => p.Name is not ("rootPrivateKey" or "rootPassword" or "useSavedSshAccess")))
                throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Requisição inválida.", "Invalid request."));
            var key = OptionalText(root, "rootPrivateKey");
            var password = OptionalText(root, "rootPassword");
            var useSavedSshAccess = false;
            if (root.TryGetProperty("useSavedSshAccess", out var saved))
            {
                if (saved.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Requisição inválida.", "Invalid request."));
                useSavedSshAccess = saved.GetBoolean();
            }
            if (useSavedSshAccess ? key != null || password != null :
                !(allowEmpty && key == null && password == null) && string.IsNullOrWhiteSpace(key) == string.IsNullOrEmpty(password))
                throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Requisição inválida.", "Invalid request."));
            return new RootAccess(key, password, useSavedSshAccess);
        }
        catch (JsonException) { throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("JSON inválido.", "Invalid JSON.")); }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer);
            CryptographicOperations.ZeroMemory(body.GetBuffer());
        }
    }

    private static string? OptionalText(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var field) || field.ValueKind == JsonValueKind.Null) return null;
        if (field.ValueKind != JsonValueKind.String) throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Campo textual inválido.", "Invalid text field."));
        return field.GetString();
    }

    private sealed class RootAccess(string? privateKey, string? password, bool useSavedSshAccess)
    {
        public string? PrivateKey { get; private set; } = privateKey;
        public string? Password { get; private set; } = password;
        public bool UseSavedSshAccess { get; } = useSavedSshAccess;
        public void Clear() { PrivateKey = null; Password = null; }
    }
}
