using DunckOps.Application.Common.Observability;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Jobs;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace DunckOps.Application.Tests.Jobs;

public sealed class RestoreDrillJobTests
{
    [Fact]
    public async Task ExecuteAsync_SchedulesBackupValidationWithoutTemporalRecoveryTarget()
    {
        using var context = TestDbFactory.Create();
        var database = DatabaseInstance.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "primary",
            DatabaseProvider.External,
            null,
            Guid.NewGuid(),
            Guid.NewGuid());
        var backup = new Backup
        {
            CompanyId = database.CompanyId,
            DatabaseInstanceId = database.Id,
            StorageConfigId = database.StorageConfigId,
            BackupName = "full",
            Type = BackupType.Full,
            Status = JobStatus.Completed,
            CompletedAt = DateTime.UtcNow.AddDays(-5),
            IntegrityVerifiedAt = DateTime.UtcNow,
            ManifestSha256 = "manifest",
            IsVerified = false
        };
        context.DatabaseInstances.Add(database);
        context.Backups.Add(backup);
        await context.SaveChangesAsync(CancellationToken.None);

        var jobs = Substitute.For<IBackgroundJobService>();
        var integrity = Substitute.For<IBackupIntegrityService>();

        var job = new RestoreDrillJob(
            context,
            Substitute.For<ILogger<RestoreDrillJob>>(),
            jobs,
            new DunckOpsMetrics(),
            integrity);

        await job.ExecuteAsync(CancellationToken.None);

        var restore = context.RestoreJobs.Should().ContainSingle().Subject;
        restore.SourceBackupId.Should().Be(backup.Id);
        restore.TargetDataDirectory.Should().Be("__DB_PITR_LATEST_BACKUP__");
        restore.RestorePoint.Should().BeAfter(backup.CompletedAt!.Value);
        jobs.Received(1).EnqueueRestoreJob(restore.Id.ToString());
    }
}
