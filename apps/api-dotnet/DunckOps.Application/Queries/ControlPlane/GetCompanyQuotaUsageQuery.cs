using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using MediatR;

namespace DunckOps.Application.Queries.ControlPlane;

public sealed record GetCompanyQuotaUsageQuery(Guid CompanyId, Guid UserId) : IRequest<CompanyQuotaUsageView>;
public sealed record CompanyQuotaUsageView(int Databases, int Servers);

public sealed class GetCompanyQuotaUsageQueryHandler(IApplicationDbContext context, IAuthorizationService authorization,
    ICompanyQuotaLock quotaLock) : IRequestHandler<GetCompanyQuotaUsageQuery, CompanyQuotaUsageView>
{
    public async Task<CompanyQuotaUsageView> Handle(GetCompanyQuotaUsageQuery request, CancellationToken ct)
    {
        if (!await authorization.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", ct)) throw new ForbiddenException();
        await using var lease = await quotaLock.AcquireAsync(request.CompanyId, ct);
        var result = new CompanyQuotaUsageView(await CompanyQuotaUsage.DatabasesAsync(context, request.CompanyId, ct),
            await CompanyQuotaUsage.ServersAsync(context, request.CompanyId, ct));
        await lease.CommitAsync(ct);
        return result;
    }
}
