using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;

namespace DunckOps.Application.Factories;

public static class DefaultBackupPolicyFactory
{
    public static BackupPolicy CreateForDatabase(Company company, DatabaseInstance database)
    {
        // Default retention for new databases: 30 days (adjustable per policy).
        var retention = (Mode: RetentionMode.Days, Value: 30);

        // PITR/WAL capability is generally tied to PostgreSQL in this orchestrator right now
        bool supportsPitr = database.Engine == DatabaseEngine.Postgresql;

        return new BackupPolicy
        {
            CompanyId = company.Id,
            ProjectId = database.ProjectId,
            DatabaseInstanceId = database.Id,
            Schedule = "0 2 * * *",
            RetentionMode = retention.Mode,
            RetentionValue = retention.Value,
            PitrEnabled = supportsPitr,
            WalIntervalSeconds = 300,
            AutoHealOnValidationFailure = true
        };
    }

    public static BackupPolicy CopyForDatabase(BackupPolicy source, DatabaseInstance database)
    {
        return new BackupPolicy
        {
            CompanyId = database.CompanyId,
            ProjectId = database.ProjectId,
            DatabaseInstanceId = database.Id,
            Schedule = source.Schedule,
            RetentionMode = source.RetentionMode,
            RetentionValue = source.RetentionValue,
            PitrEnabled = source.PitrEnabled,
            WalIntervalSeconds = source.WalIntervalSeconds,
            AutoHealOnValidationFailure = source.AutoHealOnValidationFailure
        };
    }
}
