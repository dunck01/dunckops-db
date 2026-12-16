using DunckOps.Application.Commands.ControlPlane;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Worker.Services;

// Read-only SSH probes only. No installation, restart, mutation retry, or interpretation of host availability as protection.
public sealed class ServerAgentConnectionMonitor(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<ServerAgentConnectionMonitor> logger)
    : BackgroundService
{
    private readonly Dictionary<Guid, (DateTime Due, int Failures)> schedule = new();
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("SERVER_AGENT_MONITOR_ENABLED", true)) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<IServerAgentDbContext>();
                var rows = await (from b in db.ServerAgentBindings.AsNoTracking()
                    join a in db.ServerAgentPreparationAttempts.AsNoTracking() on b.Id equals a.BindingId
                    where b.IsActive && b.State == "active" && a.IsActive && a.State == "verified" && b.CompanyId == a.CompanyId
                    select new { b.CompanyId, b.ServerId, a.RequestedByUserId }).ToListAsync(stoppingToken);
                foreach (var stale in schedule.Keys.Except(rows.Select(x => x.ServerId)).ToList()) schedule.Remove(stale);
                foreach (var row in rows.Where(x => !schedule.TryGetValue(x.ServerId, out var entry) || entry.Due <= DateTime.UtcNow))
                {
                    var healthy = false;
                    try
                    {
                        using var probeScope = scopes.CreateScope();
                        var mediator = probeScope.ServiceProvider.GetRequiredService<IMediator>();
                        var result = await mediator.Send(new ManageServerAgentWorkflowCommand(row.CompanyId, row.RequestedByUserId, row.ServerId, "diagnose"), stoppingToken);
                        healthy = result.Observation is { Fresh: true, Code: "connected" };
                    }
                    catch (Exception) when (!stoppingToken.IsCancellationRequested) { /* Only code/aggregate telemetry, never exception values or credentials. */ }
                    var failures = healthy ? 0 : Math.Min(6, schedule.GetValueOrDefault(row.ServerId).Failures + 1);
                    schedule[row.ServerId] = (DateTime.UtcNow.AddSeconds(Math.Min(900, 25 * Math.Pow(2, failures)) + Random.Shared.Next(1, 8)), failures);
                }
            }
            catch (Exception) when (!stoppingToken.IsCancellationRequested) { logger.LogWarning("Server SSH monitor catalog unavailable; no remote mutation was dispatched."); }
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }
}
