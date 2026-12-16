namespace DunckOps.Domain.Enums;

public enum RetentionMode
{
    Count,
    Days,
    Hours,
    // Grandfather-father-son: newest backup per day, ISO week and month (BackupPolicy.Gfs*).
    Gfs
}
