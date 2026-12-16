using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Queries.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using DunckOps.Domain.Entities;

namespace DunckOps.Worker.Services;

public class RealTimeHostMetricsService : BackgroundService
{
    private static readonly TimeSpan HostMetricsRetention = TimeSpan.FromHours(2);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<RealTimeHostMetricsService> _logger;

    public RealTimeHostMetricsService(
        IServiceScopeFactory scopeFactory,
        ILogger<RealTimeHostMetricsService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("RealTimeHostMetricsService is starting (polling every 5 seconds).");

        DateTime lastDbSave = DateTime.MinValue;

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var now = DateTime.UtcNow;
                var shouldSaveToDb = (now - lastDbSave).TotalSeconds >= 60;
                
                using var scope = _scopeFactory.CreateScope();
                var context = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
                var publisher = scope.ServiceProvider.GetRequiredService<IMonitoringPublisher>();
                var dockerAgentRunner = scope.ServiceProvider.GetRequiredService<IDockerAgentRunner>();

                var companies = await context.Companies.AsNoTracking()
                    .Select(c => c.Id)
                    .ToListAsync(stoppingToken);

                // One host, one agent read per cycle; every company gets the same reading.
                var reading = companies.Count > 0 ? await dockerAgentRunner.GetHostMetricsAsync(stoppingToken) : null;
                foreach (var companyId in companies)
                {
                    var snapshot = reading;
                    if (snapshot != null)
                    {
                        snapshot = snapshot with { Id = Guid.NewGuid() };

                        if (shouldSaveToDb)
                        {
                            var entity = new DunckOps.Domain.Entities.HostMetricSnapshot
                            {
                                Id = snapshot.Id,
                                CompanyId = companyId,
                                CpuUsage = snapshot.CpuUsage,
                                MemoryTotal = snapshot.MemoryTotal,
                                MemoryUsed = snapshot.MemoryUsed,
                                MemoryFree = snapshot.MemoryFree,
                                DiskTotal = snapshot.DiskTotal,
                                DiskUsed = snapshot.DiskUsed,
                                DiskFree = snapshot.DiskFree,
                                CollectedAt = snapshot.CollectedAt
                            };
                            context.HostMetricSnapshots.Add(entity);
                        }

                        // Publish to SignalR immediately for real-time frontend
                        await publisher.PublishHostMetricSnapshotAsync(companyId, snapshot);
                    }
                }

                if (shouldSaveToDb)
                {
                    await context.SaveChangesAsync(stoppingToken);
                    lastDbSave = now;

                    try
                    {
                        var cutoff = now.Subtract(HostMetricsRetention);
                        var deletedCount = await context.HostMetricSnapshots
                            .Where(snapshot => snapshot.CollectedAt < cutoff)
                            .ExecuteDeleteAsync(stoppingToken);

                        if (deletedCount > 0)
                        {
                            _logger.LogInformation(
                                "Host metrics retention applied: deleted {Count} snapshots older than 2 hours.",
                                deletedCount);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to apply the 2-hour host metrics retention policy");
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to collect real-time host metrics");
            }
        }
    }
}
