using DunckOps.Application.Common.Notifications;
using Microsoft.Extensions.Logging;

namespace DunckOps.Infrastructure.Services;

public class LoggingErrorNotificationService : IErrorNotificationService
{
    private readonly ILogger<LoggingErrorNotificationService> _logger;

    public LoggingErrorNotificationService(ILogger<LoggingErrorNotificationService> logger)
    {
        _logger = logger;
    }

    public Task NotifyAsync(ErrorNotification notification, CancellationToken cancellationToken = default)
    {
        _logger.LogError(
            "Notificação operacional preparada para Slack/Sentry: {Source} {StatusCode} {Code} {Method} {Path} TraceId={TraceId} Exception={ExceptionType} Message={Message}",
            notification.Source,
            notification.StatusCode,
            notification.Code,
            notification.Method,
            notification.Path,
            notification.TraceId,
            notification.ExceptionType,
            notification.Message);

        return Task.CompletedTask;
    }
}
