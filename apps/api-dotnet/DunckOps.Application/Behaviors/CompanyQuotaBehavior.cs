using DunckOps.Application.Interfaces;
using MediatR;

namespace DunckOps.Application.Behaviors;

public sealed class CompanyQuotaBehavior<TRequest, TResponse>(ICompanyQuotaLock quotaLock)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        if (request is not IQuotaMutationCommand mutation) return await next(cancellationToken);
        await using var lease = await quotaLock.AcquireAsync(mutation.CompanyId, cancellationToken);
        var result = await next(cancellationToken);
        await lease.CommitAsync(cancellationToken);
        return result;
    }
}
