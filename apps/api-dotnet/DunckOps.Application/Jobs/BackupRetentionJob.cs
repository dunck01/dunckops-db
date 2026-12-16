using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DunckOps.Application.Jobs;

public class BackupRetentionJob
{
    private readonly IApplicationDbContext _context;
    private readonly IBackgroundJobService _jobService;
    private readonly ILogger<BackupRetentionJob> _logger;

    public BackupRetentionJob(
        IApplicationDbContext context,
        IBackgroundJobService jobService,
        ILogger<BackupRetentionJob> logger)
    {
        _context = context;
        _jobService = jobService;
        _logger = logger;
    }

    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        var policyIds = await _context.BackupPolicys
            .AsNoTracking()
            .Where(p => p.DatabaseInstanceId != null && p.RetentionValue > 0)
            .Select(p => p.Id)
            .ToListAsync(cancellationToken);

        foreach (var policyId in policyIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await _jobService.ApplyBackupRetentionAsync(policyId, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Falha ao aplicar retenção da política {PolicyId}.", policyId);
            }
        }
    }
}
