using DunckOps.Infrastructure.Services;

namespace DunckOps.Worker.Services;

// Separate loop: a large encrypted transfer must not starve backup/restore observation or its heartbeat.
public sealed class RemotePostgresProtectionPump(IServiceScopeFactory scopes, ILogger<RemotePostgresProtectionPump> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<RemotePostgresProtectionExecutor>().PumpAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            { log.LogWarning("Remote PostgreSQL protection cycle unavailable ({FailureType}).", ex.GetType().Name); }
            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        }
    }
}
