using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Interfaces.Adapters;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace DunckOps.Infrastructure.Health;

public class TargetDatabasesHealthCheck : IHealthCheck
{
    private readonly IServiceProvider _serviceProvider;

    public TargetDatabasesHealthCheck(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            using var scope = _serviceProvider.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
            var registry = scope.ServiceProvider.GetRequiredService<IEngineAdapterRegistry>();

            var databases = await dbContext.DatabaseInstances
                .AsNoTracking()
                .Include(d => d.ConnectionSecret)
                .ToListAsync(cancellationToken);

            if (!databases.Any())
            {
                return HealthCheckResult.Healthy("Nenhum banco de dados monitorado cadastrado.");
            }

            var failures = new List<string>();
            var databaseCount = databases.Count;
            var healthyCount = 0;

            foreach (var db in databases)
            {
                if (db.ConnectionSecret == null || string.IsNullOrEmpty(db.ConnectionSecret.EncryptedValue))
                {
                    failures.Add($"Banco ID {db.Id}: Credenciais nao configuradas.");
                    continue;
                }

                try
                {
                    if (await registry.GetAdapter(db.Engine).TestConnectionAsync(db, cancellationToken)) healthyCount++;
                    else failures.Add($"Banco ID {db.Id} ({db.Engine}): Conexao autenticada indisponivel; verifique credenciais, TLS e certificado.");
                    cancellationToken.ThrowIfCancellationRequested();
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception)
                {
                    failures.Add($"Banco ID {db.Id} ({db.Engine}): Falha no diagnostico de conexao.");
                }
            }

            if (failures.Any())
            {
                var description = $"Conectividade com bancos monitorados: {healthyCount}/{databaseCount} OK. Falhas:\n" + string.Join("\n", failures);
                return healthyCount > 0
                    ? HealthCheckResult.Degraded(description)
                    : HealthCheckResult.Unhealthy(description);
            }

            return HealthCheckResult.Healthy($"Todos os {databaseCount} bancos de dados monitorados estão respondendo normalmente.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            return HealthCheckResult.Unhealthy("Erro ao validar conectividade dos bancos de dados monitorados.");
        }
    }

}
