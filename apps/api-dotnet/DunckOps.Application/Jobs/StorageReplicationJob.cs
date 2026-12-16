using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DunckOps.Application.Jobs;

public class StorageReplicationJob
{
    private readonly IApplicationDbContext _context;
    private readonly IReplicationService _replicationService;
    private readonly ILogger<StorageReplicationJob> _logger;

    public StorageReplicationJob(
        IApplicationDbContext context,
        IReplicationService replicationService,
        ILogger<StorageReplicationJob> logger)
    {
        _context = context;
        _replicationService = replicationService;
        _logger = logger;
    }

    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Iniciando processamento em background de Replicação Geográfica de Storages...");

        // Buscar bancos de dados ativos que possuem storage configurado com replicação secundária ativa
        var databasesToReplicate = await _context.DatabaseInstances
            .AsNoTracking()
            .Include(d => d.StorageConfig)
            .Where(d => d.StorageConfigId.HasValue && d.StorageConfig != null && d.StorageConfig.ReplicationStorageConfigId.HasValue)
            .Select(d => new { d.Id, d.CompanyId })
            .ToListAsync(cancellationToken);

        if (!databasesToReplicate.Any())
        {
            _logger.LogInformation("Nenhum banco de dados configurado para replicação geográfica no momento.");
            return;
        }

        _logger.LogInformation("Encontrados {Count} bancos de dados configurados para replicação geográfica.", databasesToReplicate.Count);

        foreach (var database in databasesToReplicate)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                await _replicationService.ReplicateDatabaseBackupsAsync(database.Id, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Falha ao executar replicação geográfica para o banco {DatabaseId}", database.Id);
            }
        }

        _logger.LogInformation("Concluído processamento de Replicação Geográfica de Storages.");
    }
}
