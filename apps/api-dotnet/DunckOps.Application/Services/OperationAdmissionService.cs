using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace DunckOps.Application.Services;

public sealed class OperationAdmissionService : IOperationAdmissionService
{
    private readonly IApplicationDbContext _context;
    private readonly IConfiguration _configuration;

    public OperationAdmissionService(IApplicationDbContext context, IConfiguration configuration)
    {
        _context = context;
        _configuration = configuration;
    }

    public Task<bool> CanStartBackupAsync(
        Guid databaseInstanceId,
        Guid? serverId,
        CancellationToken cancellationToken,
        Guid? excludingBackupId = null)
        => CanStartAsync(databaseInstanceId, serverId, isBackup: true, cancellationToken, excludingBackupId, null);

    public Task<bool> CanStartRestoreAsync(
        Guid databaseInstanceId,
        Guid? serverId,
        CancellationToken cancellationToken,
        Guid? excludingRestoreJobId = null)
        => CanStartAsync(databaseInstanceId, serverId, isBackup: false, cancellationToken, null, excludingRestoreJobId);

    private async Task<bool> CanStartAsync(
        Guid databaseInstanceId,
        Guid? serverId,
        bool isBackup,
        CancellationToken cancellationToken,
        Guid? excludingBackupId,
        Guid? excludingRestoreJobId)
    {
        var maxPerDatabase = Math.Max(1, ParsePositiveInt(
            isBackup ? "Jobs:MaxBackupsPerDatabase" : "Jobs:MaxRestoresPerDatabase",
            1));
        var maxPerServer = Math.Max(1, ParsePositiveInt("Jobs:MaxOperationsPerServer", 2));

        if (isBackup)
        {
            var runningBackups = await _context.Backups.AsNoTracking().CountAsync(
                b => b.DatabaseInstanceId == databaseInstanceId
                     && b.Status == JobStatus.Running
                     && (excludingBackupId == null || b.Id != excludingBackupId.Value),
                cancellationToken);
            if (runningBackups >= maxPerDatabase)
            {
                return false;
            }
        }
        else
        {
            var runningRestores = await _context.RestoreJobs.AsNoTracking().CountAsync(
                r => r.SourceDatabaseId == databaseInstanceId
                     && r.Status == JobStatus.Running
                     && (excludingRestoreJobId == null || r.Id != excludingRestoreJobId.Value),
                cancellationToken);
            if (runningRestores >= maxPerDatabase)
            {
                return false;
            }
        }

        if (!serverId.HasValue)
        {
            var runningLocalOperations = await _context.Backups.AsNoTracking().CountAsync(
                b => b.Status == JobStatus.Running &&
                     (excludingBackupId == null || b.Id != excludingBackupId.Value),
                cancellationToken);
            runningLocalOperations += await _context.RestoreJobs.AsNoTracking().CountAsync(
                r => r.Status == JobStatus.Running &&
                     (excludingRestoreJobId == null || r.Id != excludingRestoreJobId.Value),
                cancellationToken);

            return runningLocalOperations < maxPerServer;
        }

        var databaseIdsOnServer = await _context.DatabaseInstances
            .AsNoTracking()
            .Where(d => d.ServerId == serverId)
            .Select(d => d.Id)
            .ToListAsync(cancellationToken);

        var runningOnServer = await _context.Backups.AsNoTracking().CountAsync(
            b => databaseIdsOnServer.Contains(b.DatabaseInstanceId)
                 && b.Status == JobStatus.Running
                 && (excludingBackupId == null || b.Id != excludingBackupId.Value),
            cancellationToken);
        runningOnServer += await _context.RestoreJobs.AsNoTracking().CountAsync(
            r => databaseIdsOnServer.Contains(r.SourceDatabaseId)
                 && r.Status == JobStatus.Running
                 && (excludingRestoreJobId == null || r.Id != excludingRestoreJobId.Value),
            cancellationToken);

        return runningOnServer < maxPerServer;
    }

    private int ParsePositiveInt(string key, int fallback)
    {
        var value = _configuration[key];
        return int.TryParse(value, out var parsed) && parsed > 0 ? parsed : fallback;
    }
}
