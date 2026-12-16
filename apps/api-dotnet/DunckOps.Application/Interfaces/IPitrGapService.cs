using System;
using System.Threading;
using System.Threading.Tasks;

namespace DunckOps.Application.Interfaces;

public interface IPitrGapService
{
    Task ScanAndRegisterGapsAsync(Guid databaseInstanceId, CancellationToken cancellationToken);
}
