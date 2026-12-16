namespace DunckOps.Application.Common.Notifications;

public interface IErrorNotificationService
{
    Task NotifyAsync(ErrorNotification notification, CancellationToken cancellationToken = default);
}
