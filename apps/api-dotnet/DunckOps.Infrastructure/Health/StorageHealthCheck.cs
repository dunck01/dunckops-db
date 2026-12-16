using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace DunckOps.Infrastructure.Health;

public class StorageHealthCheck : IHealthCheck
{
    private readonly IServiceProvider _serviceProvider;

    public StorageHealthCheck(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            using var scope = _serviceProvider.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
            var storageService = scope.ServiceProvider.GetRequiredService<IStorageService>();

            var storageConfigs = await dbContext.StorageConfigs
                .Include(s => s.AccessKeySecret)
                .Include(s => s.SecretKeySecret)
                .Where(s => s.IsActive)
                .ToListAsync(cancellationToken);

            if (storageConfigs.Count == 0)
            {
                return HealthCheckResult.Healthy("Nenhum Object Storage ativo configurado no momento.");
            }

            foreach (var storageConfig in storageConfigs)
            {
                var buckets = await storageService.ListBucketsAsync(storageConfig, cancellationToken);
                if (!buckets.Contains(storageConfig.Bucket, StringComparer.Ordinal))
                {
                    return HealthCheckResult.Unhealthy($"O bucket configurado para '{storageConfig.Name}' não está acessível.");
                }
            }

            return HealthCheckResult.Healthy("Todas as configurações ativas de Object Storage estão acessíveis.");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("Falha ao se conectar com o Object Storage (S3/MinIO).", ex);
        }
    }
}
