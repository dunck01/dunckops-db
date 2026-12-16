using System.Net.Http.Json;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Queries.Alerts;
using DunckOps.Application.Queries.Metrics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace DunckOps.Infrastructure.Services;

public sealed class HttpMonitoringPublisher : IMonitoringPublisher
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;
    private readonly ILogger<HttpMonitoringPublisher> _logger;

    public HttpMonitoringPublisher(
        IHttpClientFactory httpClientFactory,
        IConfiguration configuration,
        ILogger<HttpMonitoringPublisher> logger)
    {
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
        _logger = logger;
    }

    public Task PublishMetricSnapshotAsync(Guid companyId, Guid databaseId, MetricSnapshotDto snapshot)
    {
        return PublishAsync(new MonitoringEventEnvelope(
            Kind: "metric-snapshot",
            CompanyId: companyId,
            DatabaseId: databaseId,
            ServerId: null,
            Status: null,
            MetricSnapshot: snapshot,
            HostMetricSnapshot: null,
            Alert: null));
    }

    public Task PublishHostMetricSnapshotAsync(Guid companyId, HostMetricSnapshotDto snapshot)
    {
        return PublishAsync(new MonitoringEventEnvelope(
            Kind: "host-metric-snapshot",
            CompanyId: companyId,
            DatabaseId: null,
            ServerId: null,
            Status: null,
            MetricSnapshot: null,
            HostMetricSnapshot: snapshot,
            Alert: null));
    }

    public Task PublishAlertAsync(Guid companyId, AlertDto alert)
    {
        return PublishAsync(new MonitoringEventEnvelope(
            Kind: "alert",
            CompanyId: companyId,
            DatabaseId: null,
            ServerId: null,
            Status: null,
            MetricSnapshot: null,
            HostMetricSnapshot: null,
            Alert: alert));
    }

    public Task PublishServerStatusAsync(Guid companyId, Guid serverId, string status)
    {
        return PublishAsync(new MonitoringEventEnvelope(
            Kind: "server-status",
            CompanyId: companyId,
            DatabaseId: null,
            ServerId: serverId,
            Status: status,
            MetricSnapshot: null,
            HostMetricSnapshot: null,
            Alert: null));
    }

    private async Task PublishAsync(MonitoringEventEnvelope envelope)
    {
        var apiUrl = _configuration["MONITORING_EVENTS_API_URL"] ??
            (string.Equals(_configuration["DOTNET_RUNNING_IN_CONTAINER"], "true", StringComparison.OrdinalIgnoreCase)
                ? "http://api:8080"
                : "http://localhost:5000");
        var sharedSecret = _configuration["MONITORING_EVENTS_SHARED_SECRET"] ?? _configuration["Jwt:Key"];

        if (string.IsNullOrWhiteSpace(apiUrl) || string.IsNullOrWhiteSpace(sharedSecret))
        {
            return;
        }

        try
        {
            var client = _httpClientFactory.CreateClient(nameof(HttpMonitoringPublisher));
            client.Timeout = TimeSpan.FromSeconds(3);

            using var request = new HttpRequestMessage(HttpMethod.Post, apiUrl.TrimEnd('/') + "/internal/monitoring-events");
            request.Headers.TryAddWithoutValidation("X-DunckOps-Monitoring-Secret", sharedSecret);
            request.Content = JsonContent.Create(envelope);

            using var response = await client.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogDebug("Monitoring event {Kind} was not accepted by API. StatusCode={StatusCode}", envelope.Kind, response.StatusCode);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to publish monitoring event {Kind} to API.", envelope.Kind);
        }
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
