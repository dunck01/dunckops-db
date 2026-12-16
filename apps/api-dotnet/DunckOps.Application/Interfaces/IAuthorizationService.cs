using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Domain.Entities;

namespace DunckOps.Application.Interfaces;

public interface IAuthorizationService
{
    Task<bool> HasRoleAtLeastAsync(Guid companyId, Guid userId, string requiredRole, CancellationToken cancellationToken);
    Task<List<Guid>?> GetAccessibleDatabaseIdsForPermissionAsync(Guid companyId, Guid userId, string permission, CancellationToken cancellationToken);
    Task<List<Guid>?> GetAccessibleProjectIdsForPermissionAsync(Guid companyId, Guid userId, string permission, CancellationToken cancellationToken);
    Task<DatabaseInstance?> AssertDatabasePermissionAsync(Guid companyId, Guid userId, Guid databaseId, string permission, CancellationToken cancellationToken);
}
