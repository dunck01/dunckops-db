using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Queries.Metrics;
using DunckOps.Application.Queries.Alerts;
using DunckOps.Api.Hubs;

namespace DunckOps.Api.Services;

public class MonitoringPublisher : IMonitoringPublisher
{
    private readonly IHubContext<MonitoringHub> _hubContext;

    public MonitoringPublisher(IHubContext<MonitoringHub> hubContext)
    {
        _hubContext = hubContext;
    }

    public async Task PublishMetricSnapshotAsync(Guid companyId, Guid databaseId, MetricSnapshotDto snapshot)
    {
        await _hubContext.Clients.Group($"company_{companyId}")
            .SendAsync("ReceiveMetricSnapshot", databaseId, snapshot);
    }

    public async Task PublishHostMetricSnapshotAsync(Guid companyId, HostMetricSnapshotDto snapshot)
    {
        await _hubContext.Clients.Group($"company_{companyId}")
            .SendAsync("ReceiveHostMetricSnapshot", snapshot);
    }

    public async Task PublishAlertAsync(Guid companyId, AlertDto alert)
    {
        await _hubContext.Clients.Group($"company_{companyId}")
            .SendAsync("ReceiveAlert", alert);
    }

    public async Task PublishServerStatusAsync(Guid companyId, Guid serverId, string status)
    {
        await _hubContext.Clients.Group($"company_{companyId}")
            .SendAsync("ReceiveServerStatus", serverId, status);
    }
}
