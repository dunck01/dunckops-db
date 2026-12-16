using System;
using System.Collections.Generic;

namespace DunckOps.Domain.Entities;

public class BackupPolicy : Entity
{
    public Guid CompanyId { get; set; }
    public Guid? ProjectId { get; set; }
    public Guid? DatabaseInstanceId { get; set; }
    public string Schedule { get; set; }
    public Enums.RetentionMode RetentionMode { get; set; }
    public int RetentionValue { get; set; }
    // RetentionMode.Gfs: how many daily, weekly and monthly points to keep.
    public int? GfsDaily { get; set; }
    public int? GfsWeekly { get; set; }
    public int? GfsMonthly { get; set; }
    public int? GfsHourly { get; set; }
    public int? GfsYearly { get; set; }
    public int? MaxBackupMiB { get; set; }
    public bool PitrEnabled { get; set; }
    public int WalIntervalSeconds { get; set; }
    public bool AutoHealOnValidationFailure { get; set; } = true;
    public DateTime? LastEnqueuedAt { get; set; }
    public DateTime? LastRetentionAt { get; set; }
    public Company Company { get; set; }
    public Project? Project { get; set; }
    public DatabaseInstance? DatabaseInstance { get; set; }
}
