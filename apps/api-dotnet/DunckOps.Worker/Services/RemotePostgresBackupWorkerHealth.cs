using DunckOps.Application.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace DunckOps.Worker.Services;

public sealed class RemotePostgresBackupWorkerHealth(IServerAgentDbContext agents) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var seen = await agents.RemotePostgresBackupWorkerHeartbeats.AsNoTracking().Where(x => x.Id == 1)
            .Select(x => (DateTime?)x.SeenAtUtc).SingleOrDefaultAsync(cancellationToken);
        return seen >= DateTime.UtcNow.AddSeconds(-45) ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("Remote backup worker heartbeat unavailable.");
    }
}
