using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace DunckOps.Infrastructure.Health;

public class DockerAgentHealthCheck : IHealthCheck
{
    private readonly IServiceProvider _serviceProvider;

    public DockerAgentHealthCheck(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            using var scope = _serviceProvider.CreateScope();
            var dockerAgentRunner = scope.ServiceProvider.GetService<IDockerAgentRunner>();
            if (dockerAgentRunner == null)
            {
                return HealthCheckResult.Healthy("IDockerAgentRunner não está registrado na DI (Docker Agent pode estar desativado).");
            }

            await dockerAgentRunner.ListContainersAsync(all: false, cancellationToken);

            return HealthCheckResult.Healthy("Conexão com o Docker Agent estabelecida e operacional.");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("Falha ao se conectar ou consultar o Docker Agent local.", ex);
        }
    }
}
