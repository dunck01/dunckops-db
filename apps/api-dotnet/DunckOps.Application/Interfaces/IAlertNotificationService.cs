using System.Threading;
using System.Threading.Tasks;
using DunckOps.Domain.Entities;

namespace DunckOps.Application.Interfaces;

public interface IAlertNotificationService
{
    Task DispatchAlertNotificationAsync(Alert alert, CancellationToken cancellationToken);
    Task<bool> TestNotificationChannelAsync(string channel, NotificationSettings settings, CancellationToken cancellationToken);
}
