using System;
using System.Threading.Tasks;
using DunckOps.Application.Queries.Metrics;
using DunckOps.Application.Queries.Alerts;

namespace DunckOps.Application.Interfaces;

public interface IMonitoringPublisher
{
    Task PublishMetricSnapshotAsync(Guid companyId, Guid databaseId, MetricSnapshotDto snapshot);
    Task PublishHostMetricSnapshotAsync(Guid companyId, HostMetricSnapshotDto snapshot);
    Task PublishAlertAsync(Guid companyId, AlertDto alert);
    Task PublishServerStatusAsync(Guid companyId, Guid serverId, string status);
}
