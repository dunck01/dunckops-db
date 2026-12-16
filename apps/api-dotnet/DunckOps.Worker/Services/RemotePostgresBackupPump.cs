using DunckOps.Infrastructure.Services;

namespace DunckOps.Worker.Services;

// Durable outbox scanner, not an HTTP request continuation. CAS owns dispatch; subsequent runs only inspect.
public sealed class RemotePostgresBackupPump(IServiceScopeFactory scopes, ILogger<RemotePostgresBackupPump> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<RemotePostgresBackupExecutor>().PumpAsync(stoppingToken);
                await scope.ServiceProvider.GetRequiredService<RemotePostgresRestoreExecutor>().PumpAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                log.LogWarning("Remote PostgreSQL backup worker cycle unavailable ({FailureType}). No mutation is retried after dispatch.", ex.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        }
    }
}
