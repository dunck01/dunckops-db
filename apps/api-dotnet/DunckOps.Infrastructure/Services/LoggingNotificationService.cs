using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using Microsoft.Extensions.Logging;

namespace DunckOps.Infrastructure.Services;

public class LoggingNotificationService : INotificationService
{
    private readonly ILogger<LoggingNotificationService> _logger;

    public LoggingNotificationService(ILogger<LoggingNotificationService> logger)
    {
        _logger = logger;
    }

    public Task SendAlertAsync(string resourceType, string resourceId, string message, CancellationToken cancellationToken = default)
    {
        // Aqui simularíamos um envio de e-mail ou webhook
        _logger.LogWarning("ALERTA [{ResourceType} - {ResourceId}]: {Message}", resourceType, resourceId, message);
        return Task.CompletedTask;
    }
}
