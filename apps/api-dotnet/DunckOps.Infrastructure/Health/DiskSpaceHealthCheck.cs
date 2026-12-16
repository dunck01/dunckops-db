using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace DunckOps.Infrastructure.Health;

public class DiskSpaceHealthCheck : IHealthCheck
{
    private readonly double _freeSpaceThresholdPercent;

    public DiskSpaceHealthCheck(double freeSpaceThresholdPercent = 10.0)
    {
        _freeSpaceThresholdPercent = freeSpaceThresholdPercent;
    }

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var currentPath = AppContext.BaseDirectory;
            var driveInfo = new DriveInfo(Path.GetPathRoot(currentPath) ?? "/");

            var totalSize = driveInfo.TotalSize;
            var freeSpace = driveInfo.AvailableFreeSpace;

            var freeSpacePercent = ((double)freeSpace / totalSize) * 100.0;
            var freeSpaceGb = freeSpace / (1024.0 * 1024.0 * 1024.0);
            var totalSizeGb = totalSize / (1024.0 * 1024.0 * 1024.0);

            var message = $"Espaço em disco: {freeSpaceGb:F2} GB livres de {totalSizeGb:F2} GB ({freeSpacePercent:F1}% livre).";

            if (freeSpacePercent < _freeSpaceThresholdPercent)
            {
                return Task.FromResult(HealthCheckResult.Degraded($"Espaço em disco abaixo do limite de {_freeSpaceThresholdPercent}%: {message}"));
            }

            return Task.FromResult(HealthCheckResult.Healthy(message));
        }
        catch (Exception ex)
        {
            return Task.FromResult(HealthCheckResult.Unhealthy("Falha ao ler informações de espaço em disco.", ex));
        }
    }
}
