using DunckOps.Application.Interfaces;
using DunckOps.Application.Queries.Alerts;
using DunckOps.Application.Queries.Metrics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DunckOps.Api.Endpoints;

public sealed class MonitoringEventsEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/internal/monitoring-events", async (
            MonitoringEventEnvelope request,
            IMonitoringPublisher publisher,
            IConfiguration configuration,
            HttpContext context) =>
        {
            var configuredSecret = configuration["MONITORING_EVENTS_SHARED_SECRET"] ?? configuration["Jwt:Key"];
            if (string.IsNullOrWhiteSpace(configuredSecret))
            {
                return Results.NotFound();
            }

            var providedSecret = context.Request.Headers["X-DunckOps-Monitoring-Secret"].ToString();
            if (!string.Equals(configuredSecret, providedSecret, StringComparison.Ordinal))
            {
                return Results.Unauthorized();
            }

            switch (request.Kind)
            {
                case "metric-snapshot" when request.DatabaseId.HasValue && request.MetricSnapshot is not null:
                    await publisher.PublishMetricSnapshotAsync(request.CompanyId, request.DatabaseId.Value, request.MetricSnapshot);
                    break;
                case "host-metric-snapshot" when request.HostMetricSnapshot is not null:
                    await publisher.PublishHostMetricSnapshotAsync(request.CompanyId, request.HostMetricSnapshot);
                    break;
                case "alert" when request.Alert is not null:
                    await publisher.PublishAlertAsync(request.CompanyId, request.Alert);
                    break;
                case "server-status" when request.ServerId.HasValue && !string.IsNullOrWhiteSpace(request.Status):
                    await publisher.PublishServerStatusAsync(request.CompanyId, request.ServerId.Value, request.Status);
                    break;
                default:
                    return Results.BadRequest(new { code = "monitoring_event.invalid" });
            }

            return Results.Accepted();
        }).AllowAnonymous();
    }
}

public sealed record MonitoringEventEnvelope(
    string Kind,
    Guid CompanyId,
    Guid? DatabaseId,
    Guid? ServerId,
    string? Status,
    MetricSnapshotDto? MetricSnapshot,
    HostMetricSnapshotDto? HostMetricSnapshot,
    AlertDto? Alert);
