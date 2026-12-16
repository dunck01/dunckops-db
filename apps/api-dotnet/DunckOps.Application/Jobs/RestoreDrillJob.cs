using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Commands.Restores;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using DunckOps.Application.Common.Observability;

namespace DunckOps.Application.Jobs;

public class RestoreDrillJob
{
    private readonly IApplicationDbContext _context;
    private readonly ILogger<RestoreDrillJob> _logger;
    private readonly IBackgroundJobService _jobService;
    private readonly DunckOpsMetrics _metrics;
    private readonly IBackupIntegrityService _integrityService;

    public RestoreDrillJob(IApplicationDbContext context, ILogger<RestoreDrillJob> logger, IBackgroundJobService jobService, DunckOpsMetrics metrics, IBackupIntegrityService integrityService)
    {
        _context = context;
        _logger = logger;
        _jobService = jobService;
        _metrics = metrics;
        _integrityService = integrityService;
    }

    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Iniciando rotina de Validação Automatizada de Restores (Restore Drills).");

        var unverifiedBackups = await _context.Backups
            .Include(b => b.DatabaseInstance)
                .ThenInclude(d => d.StorageConfig)
                    .ThenInclude(s => s!.AccessKeySecret)
            .Include(b => b.DatabaseInstance)
                .ThenInclude(d => d.StorageConfig)
                    .ThenInclude(s => s!.SecretKeySecret)
            .Where(b => b.Type == BackupType.Full && b.Status == JobStatus.Completed &&
                        b.IntegrityVerifiedAt != null && b.ManifestSha256 != null && !b.IsVerified)
            .GroupBy(b => b.DatabaseInstanceId)
            .Select(g => g.OrderByDescending(b => b.CompletedAt).FirstOrDefault())
            .ToListAsync(cancellationToken);

        if (!unverifiedBackups.Any() || unverifiedBackups.All(b => b == null))
        {
            _logger.LogInformation("Nenhum backup pendente de validação encontrado.");
            return;
        }

        foreach (var backup in unverifiedBackups.Where(b => b != null))
        {
            try
            {
                await _integrityService.VerifyAsync(backup, cancellationToken);
                await _context.SaveChangesAsync(cancellationToken);

                _logger.LogInformation("Agendando restore de validação para o Backup {BackupId} do Banco {DatabaseId}", backup!.Id, backup.DatabaseInstanceId);

                var restoreJob = new RestoreJob
                {
                    CompanyId = backup.CompanyId,
                    SourceDatabaseId = backup.DatabaseInstanceId,
                    SourceBackupId = backup.Id,
                    // A rotina agendada valida a recuperabilidade do backup, não um instante PITR arbitrário.
                    RestorePoint = DateTime.UtcNow,
                    Status = JobStatus.Pending,
                    IsValidation = true,
                    RequestedBy = "RestoreDrillSystem",
                    TargetName = "validation_temp",
                    TargetDataDirectory = CreateRestoreJobCommandHandler.LatestBackupTargetMarker
                };

                _context.RestoreJobs.Add(restoreJob);
                await _context.SaveChangesAsync(cancellationToken);

                _jobService.EnqueueRestoreJob(restoreJob.Id.ToString());
                _metrics.RestoreDrillsTotal.Add(1, new KeyValuePair<string, object?>("status", "scheduled"));
            }
            catch (Exception ex)
            {
                await _context.SaveChangesAsync(cancellationToken);
                _logger.LogError(ex, "Falha ao agendar restore de validação para o Backup {BackupId}", backup!.Id);
            }
        }

        _logger.LogInformation("Rotina de Restore Drills concluída.");
    }
}
