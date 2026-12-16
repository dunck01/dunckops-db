namespace DunckOps.Application.Interfaces;

public interface IBackgroundJobService
{
    string EnqueueBackupJob(string backupId, string backupType);
    string EnqueueRestoreJob(string restoreJobId);
    string EnqueueRestoreAfterBackupJob(string backupId, string backupType, string restoreJobId);
    string EnqueueExecutionJob(System.Guid executionId, string? queueName = null);
    System.Threading.Tasks.Task ApplyBackupRetentionAsync(System.Guid policyId, System.Threading.CancellationToken cancellationToken);
}
