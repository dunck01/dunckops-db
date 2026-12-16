using DunckOps.Infrastructure.Services;

namespace DunckOps.Worker.Services;

// Separate from protection observation so a recovery transfer cannot hide a collector stop.
public sealed class RemotePostgresRecoveryPump(IServiceScopeFactory scopes, ILogger<RemotePostgresRecoveryPump> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<RemotePostgresRecoveryExecutor>().PumpAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            { log.LogWarning("Remote PostgreSQL recovery cycle unavailable ({FailureType}).", ex.GetType().Name); }
            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        }
    }
}
