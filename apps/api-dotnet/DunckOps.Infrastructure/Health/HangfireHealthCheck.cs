using Hangfire;
using Hangfire.Storage;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace DunckOps.Infrastructure.Health;

public class HangfireHealthCheck : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var storage = JobStorage.Current;
            // Hangfire stores server heartbeats in its server table, not in a `servers` set.
            var servers = storage.GetMonitoringApi().Servers();
            if (servers == null || !servers.Any())
            {
                return Task.FromResult(HealthCheckResult.Degraded("Hangfire has no active servers."));
            }

            return Task.FromResult(HealthCheckResult.Healthy($"Hangfire is active with {servers.Count()} server(s)."));
        }
        catch (Exception ex)
        {
            return Task.FromResult(HealthCheckResult.Unhealthy("Hangfire is unreachable.", ex));
        }
    }
}
