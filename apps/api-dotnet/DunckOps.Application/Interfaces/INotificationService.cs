using System.Threading;
using System.Threading.Tasks;

namespace DunckOps.Application.Interfaces;

public interface INotificationService
{
    Task SendAlertAsync(string resourceType, string resourceId, string message, CancellationToken cancellationToken = default);
}
