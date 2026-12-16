namespace DunckOps.Domain.Enums;

public enum AlertType
{
    BackupFailed,
    StorageUnhealthy,
    PitrCompromised,
    WalArchiverStalled,
    JobDelayed,
    WorkerSchedulerStalled,
    BackupIntegrityFailed,
    RestoreValidationFailed,
    RepeatedBackupFailures,
    RepeatedRestoreFailures,
    ReplicationUnhealthy,
    DatabaseUnavailable,
    BackupSizeExceeded,
    NativeRestoreVerification,
}
