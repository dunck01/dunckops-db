using DunckOps.Infrastructure;
using Hangfire;

namespace DunckOps.Worker.Services;

public sealed class RecurringJobRegistrationService(IServiceScopeFactory scopes,
    ILogger<RecurringJobRegistrationService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var delay = TimeSpan.FromSeconds(5);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                scope.ServiceProvider.GetRequiredService<IRecurringJobManager>().RegisterOperationalJobs();
                logger.LogInformation("Operational recurring jobs registered.");
                // Work this process never started belongs to a previous worker that died (host reboot or restart).
                var startedAtUtc = System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime();
                scope.ServiceProvider.GetRequiredService<IBackgroundJobClient>()
                    .Enqueue<DunckOps.Infrastructure.Services.EngineInitialProtectionJobs>(j => j.RecoverInterruptedAsync(startedAtUtc, CancellationToken.None));
                return;
            }
            catch (Exception ex) when (ex is Hangfire.PostgreSql.PostgreSqlDistributedLockException
                or Npgsql.NpgsqlException { IsTransient: true } or TimeoutException)
            {
                logger.LogWarning("Recurring job registration temporarily unavailable ({ErrorType}); retrying in {DelaySeconds}s.",
                    ex.GetType().Name, delay.TotalSeconds);
            }
            await Task.Delay(delay, stoppingToken);
            delay = TimeSpan.FromSeconds(Math.Min(60, delay.TotalSeconds * 2));
        }
    }
}
