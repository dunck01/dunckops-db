using System.Threading;
using System.Threading.Tasks;

namespace DunckOps.Application.Interfaces;

public sealed record LocalDependencyStatus(string Status, string Message);

public sealed record LocalEnvironmentStatusDto(
    bool Enabled,
    bool Ready,
    LocalDependencyStatus DockerAgent,
    LocalDependencyStatus BackupRuntime,
    LocalDependencyStatus Minio,
    LocalDependencyStatus PostgresDemo
);

public interface ILocalEnvironmentProbe
{
    Task<LocalEnvironmentStatusDto> GetStatusAsync(CancellationToken cancellationToken);
}
