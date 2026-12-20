using System;
using System.Collections.Generic;

namespace DunckOps.Domain.Entities;

public class DatabaseInstance : Entity
{
    public Guid CompanyId { get; private set; }
    public Guid ProjectId { get; private set; }
    public Guid? ServerId { get; private set; }
    public string Name { get; private set; }
    public Enums.DatabaseEngine Engine { get; private set; }
    public string? Version { get; private set; }
    public string Host { get; private set; }
    public string? ContainerId { get; private set; }
    public int Port { get; private set; }
    // Host-side endpoint the agent published for a managed container (bind address + port); null when unknown.
    public string? PublishedBindAddress { get; private set; }
    public int? PublishedPort { get; private set; }
    // Internet access through the agent's proxy (the database itself keeps its published address): port on every
    // interface of the server and optional source allowlist (IPs/CIDRs, comma-separated; null = any source).
    public bool PublicAccessEnabled { get; private set; }
    public int? PublicPort { get; private set; }
    public string? PublicAllowedSources { get; private set; }
    // Native engines (MySQL, MariaDB, MongoDB, Cassandra): how often a new snapshot is verified. Null means daily.
    public string? NativeVerificationSchedule { get; private set; }
    public string? NativeVerificationCron { get; private set; }
    public DateTime? NativeScheduleChangedAtUtc { get; private set; }
    // Native engines: grandfather-father-son retention of verified snapshots. Null keeps the plan's retention in days.
    public int? NativeGfsDaily { get; private set; }
    public int? NativeGfsWeekly { get; private set; }
    public int? NativeGfsMonthly { get; private set; }
    public int? NativeGfsHourly { get; private set; }
    public int? NativeGfsYearly { get; private set; }
    public int? NativeMaxBackupMiB { get; private set; }
    // Registered by the user as an external / cloud-managed database (RDS, Cloud SQL, Atlas): scheduled logical dumps only.
    // Managed databases inside a DunckOps PostgreSQL container are External too, but keep WAL-G protection.
    public bool LogicalBackupOnly { get; private set; }
    public string DatabaseName { get; private set; }
    public Enums.HealthStatus Status { get; private set; }
    public Enums.DatabaseProvider Provider { get; private set; }
    public Guid ConnectionSecretId { get; private set; }
    public Guid? StorageConfigId { get; private set; }
    public bool IsClone { get; private set; }
    public bool IsTemporary { get; private set; }
    public Guid? ClonedFromId { get; private set; }
    public Guid? LineageRootId { get; private set; }
    public bool IsDefaultBranch { get; private set; }
    public bool IsProtectedBranch { get; private set; }
    public Enums.DatabaseBranchRole BranchRole { get; private set; }
    public Enums.DatabaseComputeProfile ComputeProfile { get; private set; }
    public Guid? PromotedFromId { get; private set; }
    public DateTime? PromotedAt { get; private set; }
    public Guid? BackupEncryptionSecretId { get; private set; }
    public int? ApplyDelaySeconds { get; private set; }
    public bool ReplayPaused { get; private set; }
    public DateTime? ReplayPausedAt { get; private set; }

    private DatabaseInstance() { } // For EF Core

    public static DatabaseInstance Create(
        Guid companyId,
        Guid projectId,
        string name,
        Enums.DatabaseProvider provider,
        Guid? serverId,
        Guid? storageConfigId,
        Guid connectionSecretId,
        Enums.DatabaseEngine engine = Enums.DatabaseEngine.Postgresql,
        string host = "localhost",
        int port = 5432,
        string databaseName = "postgres")
    {
        return new DatabaseInstance
        {
            CompanyId = companyId,
            ProjectId = projectId,
            Name = name,
            Engine = engine,
            Host = host,
            Port = port,
            DatabaseName = databaseName,
            Provider = provider,
            ServerId = serverId,
            StorageConfigId = storageConfigId,
            ConnectionSecretId = connectionSecretId,
            Status = Enums.HealthStatus.Unknown,
            IsDefaultBranch = true,
            BranchRole = Enums.DatabaseBranchRole.Primary,
            ComputeProfile = Enums.DatabaseComputeProfile.Production
        };
    }

    public static DatabaseInstance CreateClone(
        Guid companyId,
        Guid projectId,
        string name,
        Enums.DatabaseProvider provider,
        Guid? storageConfigId,
        Guid connectionSecretId,
        Guid clonedFromId,
        Enums.DatabaseEngine engine = Enums.DatabaseEngine.Postgresql,
        string host = "localhost",
        int port = 5432,
        string databaseName = "postgres")
    {
        var clone = Create(companyId, projectId, name, provider, null, storageConfigId, connectionSecretId, engine, host, port, databaseName);
        clone.IsClone = true;
        clone.IsTemporary = false;
        clone.ClonedFromId = clonedFromId;
        clone.LineageRootId = clonedFromId;
        clone.IsDefaultBranch = false;
        clone.IsProtectedBranch = false;
        clone.BranchRole = Enums.DatabaseBranchRole.Branch;
        clone.ComputeProfile = Enums.DatabaseComputeProfile.Light;
        return clone;
    }

    public void SetLineageRoot(Guid lineageRootId)
    {
        LineageRootId = lineageRootId;
        MarkAsUpdated();
    }

    public void SetComputeProfile(Enums.DatabaseComputeProfile profile)
    {
        ComputeProfile = profile;
        MarkAsUpdated();
    }

    public void SetProtected(bool isProtected)
    {
        IsProtectedBranch = isProtected;
        MarkAsUpdated();
    }

    public void ConfigureAsDelayedStandby(int applyDelaySeconds)
    {
        IsClone = true;
        IsTemporary = false;
        IsDefaultBranch = false;
        IsProtectedBranch = true;
        BranchRole = Enums.DatabaseBranchRole.DelayedStandby;
        ComputeProfile = Enums.DatabaseComputeProfile.Light;
        ApplyDelaySeconds = applyDelaySeconds;
        ReplayPaused = false;
        ReplayPausedAt = null;
        MarkAsUpdated();
    }

    public void SetApplyDelay(int applyDelaySeconds)
    {
        ApplyDelaySeconds = applyDelaySeconds;
        MarkAsUpdated();
    }

    public void PauseReplay()
    {
        ReplayPaused = true;
        ReplayPausedAt = DateTime.UtcNow;
        MarkAsUpdated();
    }

    public void ResumeReplay()
    {
        ReplayPaused = false;
        ReplayPausedAt = null;
        MarkAsUpdated();
    }

    public void ClearDelayedStandbyState()
    {
        ApplyDelaySeconds = null;
        ReplayPaused = false;
        ReplayPausedAt = null;
        MarkAsUpdated();
    }

    public bool IsDelayedStandby => BranchRole == Enums.DatabaseBranchRole.DelayedStandby;

    public void PromoteToPrimary(Guid? promotedFromId = null)
    {
        IsClone = false;
        IsDefaultBranch = true;
        IsProtectedBranch = true;
        BranchRole = Enums.DatabaseBranchRole.Primary;
        ComputeProfile = Enums.DatabaseComputeProfile.Production;
        PromotedFromId = promotedFromId;
        PromotedAt = DateTime.UtcNow;
        ClearDelayedStandbyState();
        MarkAsUpdated();
    }

    public void DemoteToBackup()
    {
        IsDefaultBranch = false;
        IsProtectedBranch = true;
        BranchRole = Enums.DatabaseBranchRole.Backup;
        MarkAsUpdated();
    }

    public void DisconnectFromParent()
    {
        IsClone = false;
        ClonedFromId = null;
        LineageRootId = null;
        BranchRole = Enums.DatabaseBranchRole.Primary;
        IsDefaultBranch = true;
        MarkAsUpdated();
    }

    public void UpdateStatus(Enums.HealthStatus newStatus)
    {
        Status = newStatus;
        MarkAsUpdated();
    }

    public void Rename(string name)
    {
        Name = name;
        MarkAsUpdated();
    }

    public void SetPublishedEndpoint(string bindAddress, int port)
    {
        if (port is < 1 or > 65535 || !System.Net.IPAddress.TryParse(bindAddress, out _)) return;
        PublishedBindAddress = bindAddress;
        PublishedPort = port;
        MarkAsUpdated();
    }

    public void SetPublicAccess(bool enabled, int? port, string? allowedSources)
    {
        PublicAccessEnabled = enabled && port is > 0 and <= 65535;
        PublicPort = PublicAccessEnabled ? port : null;
        PublicAllowedSources = PublicAccessEnabled && !string.IsNullOrWhiteSpace(allowedSources) ? allowedSources : null;
        MarkAsUpdated();
    }

    public void SetNativeMaxBackupMiB(int? limit) => NativeMaxBackupMiB = limit;
    public void MarkLogicalBackupOnly() => LogicalBackupOnly = true;

    public void SetNativeGfs(int? daily, int? weekly, int? monthly, int? hourly = null, int? yearly = null)
    {
        if (daily is null) { NativeGfsDaily = NativeGfsWeekly = NativeGfsMonthly = NativeGfsHourly = NativeGfsYearly = null; MarkAsUpdated(); return; }
        if (daily is < 1 or > 90 || weekly is < 0 or > 52 || monthly is < 0 or > 36 || hourly is < 0 or > 168 || yearly is < 0 or > 10) throw new ArgumentException("native_gfs.invalid");
        NativeGfsDaily = daily; NativeGfsWeekly = weekly ?? 0; NativeGfsMonthly = monthly ?? 0;
        NativeGfsHourly = hourly ?? 0; NativeGfsYearly = yearly ?? 0;
        MarkAsUpdated();
    }

    public void SetNativeVerificationSchedule(string schedule, string? cron = null)
    {
        if (schedule is not ("daily" or "weekly" or "manual" or "cron")) throw new ArgumentException("native_verification.schedule_invalid");
        cron = schedule == "cron" ? cron?.Trim() : null;
        if (schedule == "cron" && string.IsNullOrEmpty(cron)) throw new ArgumentException("native_verification.cron_invalid");
        if (schedule != NativeVerificationSchedule || cron != NativeVerificationCron) NativeScheduleChangedAtUtc = DateTime.UtcNow;
        NativeVerificationCron = cron;
        NativeVerificationSchedule = schedule;
        MarkAsUpdated();
    }

    public void UpdateVersion(string version)
    {
        Version = version;
        MarkAsUpdated();
    }

    public void SetContainerId(string containerId)
    {
        if (containerId.Length != 64 || containerId.Any(c => !((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))))
            throw new ArgumentException("Full container ID required.", nameof(containerId));
        ContainerId = containerId;
        MarkAsUpdated();
    }

    public void UpdateStorageConfig(Guid? storageConfigId)
    {
        StorageConfigId = storageConfigId;
        MarkAsUpdated();
    }

    public void UpdateConnectionSettings(string host, int port, string databaseName)
    {
        Host = host;
        Port = port;
        DatabaseName = databaseName;
        MarkAsUpdated();
    }

    public void SetBackupEncryptionSecret(Guid? secretId)
    {
        BackupEncryptionSecretId = secretId;
        MarkAsUpdated();
    }

    public string ResolveContainerName()
    {
        if (!string.IsNullOrWhiteSpace(ContainerId))
            return ContainerId.Trim();

        if (!string.IsNullOrWhiteSpace(Host) &&
            !Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) &&
            !Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase))
        {
            var hostPart = Host.Split(':')[0].Split(',')[0].Trim();
            if (!string.IsNullOrWhiteSpace(hostPart))
                return hostPart;
        }

        return Name.Trim();
    }

    // Docker's embedded DNS resolves a container only by name or short ID; never by the full ID.
    // Agent operations (exec, allowlist, cleanup) use the full ID from ResolveContainerName(), while
    // database connections made from inside the control plane need this Docker-resolvable name.
    public string ResolveContainerDnsName()
    {
        if (ContainerId?.Length == 64 && ContainerId.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
            return ContainerId[..12];

        return ResolveContainerName();
    }

    public Company Company { get; set; }
    public Project Project { get; set; }
    public Server? Server { get; set; }
    public Secret ConnectionSecret { get; set; }
    public StorageConfig? StorageConfig { get; set; }
    public Secret? BackupEncryptionSecret { get; set; }
    public DatabaseInstance? ClonedFrom { get; set; }
    public DatabaseInstance? LineageRoot { get; set; }
    public DatabaseInstance? PromotedFrom { get; set; }
    public ICollection<DatabaseInstance> Clones { get; set; } = new List<DatabaseInstance>();
    public ICollection<DatabaseInstance> LineageBranches { get; set; } = new List<DatabaseInstance>();
    public ICollection<DatabaseInstance> Promotions { get; set; } = new List<DatabaseInstance>();
    public ICollection<Backup> Backups { get; set; } = new List<Backup>();
    public ICollection<RestoreJob> RestoreSources { get; set; } = new List<RestoreJob>();
    public ICollection<RestoreJob> RestoreTargets { get; set; } = new List<RestoreJob>();
    public ICollection<DatabaseAccess> DatabaseAccess { get; set; } = new List<DatabaseAccess>();
    public ICollection<BackupPolicy> BackupPolicies { get; set; } = new List<BackupPolicy>();
    public ICollection<MetricSnapshot> MetricSnapshots { get; set; } = new List<MetricSnapshot>();
    public ICollection<PitrGap> PitrGaps { get; set; } = new List<PitrGap>();
}
