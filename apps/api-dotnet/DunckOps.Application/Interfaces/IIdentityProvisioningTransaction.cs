namespace DunckOps.Application.Interfaces;

public interface IIdentityProvisioningTransaction : IAsyncDisposable
{
    Task BeginAsync(CancellationToken cancellationToken);
    Task CommitAsync(CancellationToken cancellationToken);
}
