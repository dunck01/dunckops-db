using System.Text.Json.Serialization;
using DunckOps.Application.Commands.ControlPlane;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace DunckOps.Api.Endpoints;

public sealed class ServerAccessRecoveryEndpoints : IEndpoint
{
    public sealed class Request
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public string? Passphrase { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public string? Package { get; set; }
        public bool Consent { get; set; }
        public string? RootPrivateKey { get; set; }
        public string? RootPassword { get; set; }
        public override string ToString() => nameof(Request);
        public void Clear() { Passphrase = null; Package = null; RootPrivateKey = null; RootPassword = null; }
    }
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/server-access-recovery").RequireAuthorization().RequireRateLimiting("sensitive");
        group.MapPost("/{serverId:guid}/export", async (Guid serverId, Request request, IMediator mediator, HttpContext http, CancellationToken ct) =>
        {
            try
            {
                var result = await mediator.Send(new ManageServerAccessRecoveryCommand(EndpointClaims.GetCompanyId(http), EndpointClaims.GetUserId(http),
                    "export", serverId, request.Consent, request.Passphrase), ct);
                http.Response.Headers.CacheControl = "no-store";
                return Results.File(result.Download!, "application/octet-stream", $"dunckops-ssh-{serverId:N}.recovery");
            }
            finally { request.Clear(); }
        }).WithMetadata(new RequestSizeLimitAttribute(4096));
        foreach (var value in new[] { "preview", "restore", "rewrap" })
        {
            var action = value;
            group.MapPost("/" + action, async (Request request, IMediator mediator, HttpContext http, CancellationToken ct) =>
            {
                try
                {
                    http.Response.Headers.CacheControl = "no-store";
                    return Results.Ok(await mediator.Send(new ManageServerAccessRecoveryCommand(EndpointClaims.GetCompanyId(http), EndpointClaims.GetUserId(http),
                        action, Guid.Empty, request.Consent, request.Passphrase, request.Package, request.RootPrivateKey, request.RootPassword), ct));
                }
                finally { request.Clear(); }
            }).WithMetadata(new RequestSizeLimitAttribute(6 * 1024 * 1024));
        }
    }
}
