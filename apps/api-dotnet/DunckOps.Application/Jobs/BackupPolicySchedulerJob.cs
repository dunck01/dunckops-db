using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Cronos;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DunckOps.Application.Jobs;

public class BackupPolicySchedulerJob
{
    private readonly IApplicationDbContext _context;
    private readonly IBackgroundJobService _jobService;
    private readonly ILogger<BackupPolicySchedulerJob> _logger;

    public BackupPolicySchedulerJob(
        IApplicationDbContext context,
        IBackgroundJobService jobService,
        ILogger<BackupPolicySchedulerJob> logger)
    {
        _context = context;
        _jobService = jobService;
        _logger = logger;
    }

    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        var policies = await _context.BackupPolicys
            .Where(p => p.DatabaseInstanceId != null && !string.IsNullOrWhiteSpace(p.Schedule))
            .ToListAsync(cancellationToken);

        foreach (var policy in policies)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                if (!TryGetDueOccurrence(policy, out var lastSlot))
                {
                    continue;
                }

                var databaseId = policy.DatabaseInstanceId!.Value;
                var lastFullAt = await _context.Backups
                    .Where(b =>
                        b.DatabaseInstanceId == databaseId &&
                        b.Type == BackupType.Full &&
                        b.Status == JobStatus.Completed)
                    .MaxAsync(b => (DateTime?)(b.CompletedAt ?? b.CreatedAt), cancellationToken);
                if (lastFullAt.HasValue && lastFullAt.Value >= lastSlot)
                {
                    policy.LastEnqueuedAt = DateTime.UtcNow;
                    policy.MarkAsUpdated();
                    await _context.SaveChangesAsync(cancellationToken);
                    continue;
                }

                var inFlight = await _context.Backups
                    .Where(
                        b => b.DatabaseInstanceId == databaseId &&
                             b.Type == BackupType.Full &&
                             (b.Status == JobStatus.Pending || b.Status == JobStatus.Running))
                    .OrderBy(b => b.CreatedAt)
                    .FirstOrDefaultAsync(
                        cancellationToken);
                if (inFlight is not null &&
                    inFlight.Status == JobStatus.Pending &&
                    inFlight.BackupName.StartsWith("ScheduledFull_", StringComparison.Ordinal) &&
                    !string.Equals(inFlight.LockedBy, "scheduler:enqueued", StringComparison.Ordinal) &&
                    inFlight.CreatedAt < DateTime.UtcNow.AddMinutes(-10))
                {
                    try
                    {
                        _jobService.EnqueueBackupJob(inFlight.Id.ToString(), "full");
                        inFlight.LockedBy = "scheduler:enqueued";
                        inFlight.LockedAt = DateTime.UtcNow;
                        await _context.SaveChangesAsync(cancellationToken);
                    }
                    catch (Exception enqueueException)
                    {
                        inFlight.Status = JobStatus.Failed;
                        inFlight.ErrorMessage = $"Falha ao recuperar backup agendado: {enqueueException.Message}";
                        inFlight.CompletedAt = DateTime.UtcNow;
                        await _context.SaveChangesAsync(cancellationToken);
                        throw;
                    }
                }

                if (inFlight is not null)
                {
                    continue;
                }

                var database = await _context.DatabaseInstances
                    .AsNoTracking()
                    .FirstOrDefaultAsync(d => d.Id == databaseId && d.CompanyId == policy.CompanyId, cancellationToken);
                if (database == null || database.BranchRole == DatabaseBranchRole.DelayedStandby)
                {
                    continue;
                }

                // External databases without an SSH-prepared server (RDS, Cloud SQL...) get logical dumps from LogicalBackupService instead.
                // Managed databases inside a DunckOps PostgreSQL are covered by that server's own backups.
                if (database.LogicalBackupOnly ||
                    await DunckOps.Application.Common.Helpers.ManagedClusterDatabase.SharesClusterAsync(_context, database, cancellationToken))
                {
                    continue;
                }

                var backup = new Backup
                {
                    CompanyId = policy.CompanyId,
                    DatabaseInstanceId = database.Id,
                    StorageConfigId = database.StorageConfigId,
                    BackupName = $"ScheduledFull_{DateTime.UtcNow:yyyyMMddHHmmss}",
                    Type = BackupType.Full,
                    Status = JobStatus.Pending,
                    CorrelationId = Guid.NewGuid(),
                    EncryptionSecretId = database.BackupEncryptionSecretId
                };

                _context.Backups.Add(backup);
                policy.LastEnqueuedAt = DateTime.UtcNow;
                policy.MarkAsUpdated();
                await _context.SaveChangesAsync(cancellationToken);

                try
                {
                    _jobService.EnqueueBackupJob(backup.Id.ToString(), "full");
                    backup.LockedBy = "scheduler:enqueued";
                    backup.LockedAt = DateTime.UtcNow;
                    await _context.SaveChangesAsync(cancellationToken);
                }
                catch (Exception enqueueException)
                {
                    var errorMessage = $"Falha ao enfileirar backup agendado: {enqueueException.Message}";
                    backup.Status = JobStatus.Failed;
                    backup.ErrorMessage = errorMessage.Length <= 1000 ? errorMessage : errorMessage[..1000];
                    backup.CompletedAt = DateTime.UtcNow;
                    await _context.SaveChangesAsync(cancellationToken);
                    throw;
                }
                _logger.LogInformation(
                    "Backup agendado pela política {PolicyId} para o banco {DatabaseId}. BackupId={BackupId}",
                    policy.Id,
                    database.Id,
                    backup.Id);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Falha ao avaliar a política de backup {PolicyId}.", policy.Id);
            }
        }
    }

    private static bool TryGetDueOccurrence(BackupPolicy policy, out DateTime dueAt)
    {
        dueAt = default;
        CronExpression expression;
        try
        {
            expression = CronExpression.Parse(policy.Schedule);
        }
        catch (CronFormatException)
        {
            return false;
        }

        var from = DateTime.SpecifyKind(policy.LastEnqueuedAt ?? policy.CreatedAt, DateTimeKind.Utc);
        var now = DateTime.UtcNow;
        DateTime lastSlot = default;
        foreach (var occurrence in expression.GetOccurrences(from, now, TimeZoneInfo.Utc))
        {
            lastSlot = occurrence;
        }

        if (lastSlot == default)
        {
            return false;
        }

        dueAt = lastSlot;
        return true;
    }
}
