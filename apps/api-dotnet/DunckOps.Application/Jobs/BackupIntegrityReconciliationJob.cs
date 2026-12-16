using DunckOps.Application.Interfaces;
using DunckOps.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace DunckOps.Application.Jobs;

public sealed class BackupIntegrityReconciliationJob
{
    private readonly IApplicationDbContext _context;
    private readonly IBackupIntegrityService _integrityService;
    private readonly IConfiguration _configuration;
    private readonly ILogger<BackupIntegrityReconciliationJob> _logger;

    public BackupIntegrityReconciliationJob(
        IApplicationDbContext context,
        IBackupIntegrityService integrityService,
        IConfiguration configuration,
        ILogger<BackupIntegrityReconciliationJob> logger)
    {
        _context = context;
        _integrityService = integrityService;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        var maxAgeHours = ParsePositiveInt(_configuration["BackupIntegrity:MaxAgeHours"], 24);
        var batchSize = ParsePositiveInt(_configuration["BackupIntegrity:BatchSize"], 25);
        var cutoff = DateTime.UtcNow.AddHours(-Math.Max(1, maxAgeHours));

        var backupIds = await _context.Backups
            .AsNoTracking()
            .Where(b => b.Type == BackupType.Full && b.Status == JobStatus.Completed &&
                (b.IntegrityCheckedAt == null || b.IntegrityCheckedAt < cutoff))
            .OrderBy(b => b.IntegrityCheckedAt != null)
            .ThenBy(b => b.IntegrityCheckedAt)
            .ThenBy(b => b.CompletedAt)
            .Select(b => b.Id)
            .Take(Math.Clamp(batchSize, 1, 200))
            .ToListAsync(cancellationToken);

        foreach (var backupId in backupIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var backup = await _context.Backups
                .Include(b => b.DatabaseInstance)
                    .ThenInclude(d => d.StorageConfig)
                        .ThenInclude(s => s!.AccessKeySecret)
                .Include(b => b.DatabaseInstance)
                    .ThenInclude(d => d.StorageConfig)
                        .ThenInclude(s => s!.SecretKeySecret)
                .FirstOrDefaultAsync(b => b.Id == backupId, cancellationToken);
            if (backup == null)
                continue;

            try
            {
                await _integrityService.VerifyAsync(backup, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Falha ao reconciliar integridade do backup {BackupId}.", backup.Id);
            }
        }

        _logger.LogInformation("Reconciliação de integridade processou {Count} backups.", backupIds.Count);
    }

    private static int ParsePositiveInt(string? value, int fallback) =>
        int.TryParse(value, out var parsed) && parsed > 0 ? parsed : fallback;
}
