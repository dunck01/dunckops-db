using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DunckOps.Application.Jobs;

public class PitrGapScannerJob
{
    private readonly IApplicationDbContext _context;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<PitrGapScannerJob> _logger;

    public PitrGapScannerJob(
        IApplicationDbContext context,
        IServiceScopeFactory scopeFactory,
        ILogger<PitrGapScannerJob> logger)
    {
        _context = context;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    // Runs every 5 min (the PITR point only becomes restorable after a scan); never overlap a slow scan.
    private static readonly SemaphoreSlim Running = new(1, 1);

    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        if (!await Running.WaitAsync(0, cancellationToken))
        {
            _logger.LogInformation("Varredura de gaps de PITR anterior ainda em execução; esta rodada foi ignorada.");
            return;
        }
        try { await ScanAsync(cancellationToken); }
        finally { Running.Release(); }
    }

    private async Task ScanAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Iniciando execução do job recorrente de varredura de gaps de PITR.");

        // Buscar todos os bancos de dados ativos que têm PITR ativo na sua política de backup
        var databases = await _context.BackupPolicys
            .AsNoTracking()
            .Where(p => p.PitrEnabled && p.DatabaseInstanceId.HasValue)
            .Select(p => new { DatabaseId = p.DatabaseInstanceId!.Value, p.CompanyId })
            .Distinct()
            .ToListAsync(cancellationToken);

        _logger.LogInformation("Encontradas {Count} bases de dados candidatas para varredura de gaps.", databases.Count);

        foreach (var database in databases)
        {
            try
            {
                // A failed save must not leave pending changes for the next database.
                await using var scope = _scopeFactory.CreateAsyncScope();
                var pitrGapService = scope.ServiceProvider.GetRequiredService<IPitrGapService>();
                await pitrGapService.ScanAndRegisterGapsAsync(database.DatabaseId, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erro ao escanear gaps de PITR para base de dados {DatabaseId} no job recorrente.", database.DatabaseId);
            }
        }

        _logger.LogInformation("Job de varredura de gaps de PITR concluído.");
    }
}
