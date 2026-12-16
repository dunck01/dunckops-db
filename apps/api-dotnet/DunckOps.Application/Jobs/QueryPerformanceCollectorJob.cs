using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DunckOps.Application.Jobs;

public class QueryPerformanceCollectorJob
{
    private readonly IApplicationDbContext _context;
    private readonly IDatabaseMetricReader _databaseMetricReader;
    private readonly ILogger<QueryPerformanceCollectorJob> _logger;

    public QueryPerformanceCollectorJob(
        IApplicationDbContext context,
        IDatabaseMetricReader databaseMetricReader,
        ILogger<QueryPerformanceCollectorJob> logger)
    {
        _context = context;
        _databaseMetricReader = databaseMetricReader;
        _logger = logger;
    }

    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Iniciando coleta de Query Performance...");

        var databases = await _context.DatabaseInstances
            .Where(d => !d.IsTemporary)
            .AsNoTracking()
            .Include(d => d.ConnectionSecret)
            .ToListAsync(cancellationToken);

        var now = DateTime.UtcNow;
        var newSnapshots = new List<QueryPerformanceSnapshot>();

        foreach (var database in databases)
        {
            if (database.Engine != DatabaseEngine.Postgresql)
            {
                continue;
            }

            _logger.LogInformation("Coletando performance de queries para database: {DatabaseId} ({DatabaseName})", database.Id, database.Name);

            var queryMetrics = await _databaseMetricReader.CollectQueryPerformanceAsync(database, cancellationToken);

            foreach (var metric in queryMetrics)
            {
                newSnapshots.Add(new QueryPerformanceSnapshot
                {
                    CompanyId = database.CompanyId,
                    DatabaseInstanceId = database.Id,
                    QueryHash = metric.QueryHash,
                    QueryText = metric.QueryText,
                    Calls = metric.Calls,
                    TotalTimeMs = metric.TotalTimeMs,
                    MeanTimeMs = metric.MeanTimeMs,
                    MaxTimeMs = metric.MaxTimeMs,
                    MinTimeMs = metric.MinTimeMs,
                    Rows = metric.Rows,
                    SharedBlksHit = metric.SharedBlksHit,
                    SharedBlksRead = metric.SharedBlksRead,
                    StddevTimeMs = metric.StddevTimeMs,
                    CollectedAt = now
                });
            }
        }

        if (newSnapshots.Count > 0)
        {
            _context.QueryPerformanceSnapshots.AddRange(newSnapshots);
            await _context.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Salvos {Count} novos snapshots de performance de queries.", newSnapshots.Count);
        }

        // Aplicar política de retenção de 30 dias
        try
        {
            var cutoff = now.AddDays(-30);
            var deletedCount = await _context.QueryPerformanceSnapshots
                .Where(q => q.CollectedAt < cutoff)
                .ExecuteDeleteAsync(cancellationToken);

            if (deletedCount > 0)
            {
                _logger.LogInformation("Retenção aplicada: Deletados {Count} snapshots antigos de performance de queries.", deletedCount);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erro ao aplicar política de retenção para QueryPerformanceSnapshots.");
        }
    }
}
