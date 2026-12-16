using DunckOps.Domain.Entities;
using DunckOps.Domain.Models;

namespace DunckOps.Application.Interfaces.Adapters;

public interface IEnginePreflight
{
    Task<EnginePreflightResult> RunAsync(DatabaseInstance instance, CancellationToken cancellationToken = default,
        string? certificateHost = null);
}
