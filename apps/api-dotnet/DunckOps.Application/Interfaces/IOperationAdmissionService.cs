using System;
using System.Threading;
using System.Threading.Tasks;

namespace DunckOps.Application.Interfaces;

public interface IOperationAdmissionService
{
    Task<bool> CanStartBackupAsync(
        Guid databaseInstanceId,
        Guid? serverId,
        CancellationToken cancellationToken,
        Guid? excludingBackupId = null);
    Task<bool> CanStartRestoreAsync(
        Guid databaseInstanceId,
        Guid? serverId,
        CancellationToken cancellationToken,
        Guid? excludingRestoreJobId = null);
}
