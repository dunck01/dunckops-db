using DunckOps.Application.Interfaces;
using DunckOps.Application.Queries.Alerts;
using DunckOps.Application.Queries.Metrics;

namespace DunckOps.Infrastructure.Services;

public sealed class NoOpMonitoringPublisher : IMonitoringPublisher
{
    public Task PublishMetricSnapshotAsync(Guid companyId, Guid databaseId, MetricSnapshotDto snapshot) => Task.CompletedTask;

    public Task PublishHostMetricSnapshotAsync(Guid companyId, HostMetricSnapshotDto snapshot) => Task.CompletedTask;

    public Task PublishAlertAsync(Guid companyId, AlertDto alert) => Task.CompletedTask;

    public Task PublishServerStatusAsync(Guid companyId, Guid serverId, string status) => Task.CompletedTask;
}
