using System;
using System.Collections.Generic;

namespace DunckOps.Domain.Entities;

public class Company : Entity
{
    public string Name { get; set; }
    public string Slug { get; set; }
    public Enums.CompanyStatus Status { get; set; }
    public new bool IsActive => Status == Enums.CompanyStatus.Active;
    public string? CoolifyUrl { get; set; }
    public Guid? CoolifyApiKeySecretId { get; set; }
    public float? ThemePrimaryHue { get; set; }
    public float? ThemePrimarySaturation { get; set; }
    public ICollection<Project> Projects { get; set; } = new List<Project>();
    public ICollection<StorageConfig> StorageConfigs { get; set; } = new List<StorageConfig>();
    public ICollection<DatabaseInstance> Databases { get; set; } = new List<DatabaseInstance>();
    public ICollection<Server> Servers { get; set; } = new List<Server>();
    public ICollection<Secret> Secrets { get; set; } = new List<Secret>();
    public ICollection<Backup> Backups { get; set; } = new List<Backup>();
    public ICollection<RestoreJob> RestoreJobs { get; set; } = new List<RestoreJob>();
    public ICollection<AuditLog> AuditLogs { get; set; } = new List<AuditLog>();
    public ICollection<CompanyMember> Members { get; set; } = new List<CompanyMember>();
    public ICollection<ApiKey> ApiKeys { get; set; } = new List<ApiKey>();
    public ICollection<DatabaseAccess> DatabaseAccess { get; set; } = new List<DatabaseAccess>();
    public ICollection<BackupPolicy> BackupPolicies { get; set; } = new List<BackupPolicy>();
    public ICollection<MetricSnapshot> MetricSnapshots { get; set; } = new List<MetricSnapshot>();
    public ICollection<HostMetricSnapshot> HostMetricSnapshots { get; set; } = new List<HostMetricSnapshot>();
    public ICollection<Alert> Alerts { get; set; } = new List<Alert>();
    public ICollection<AuthSession> AuthSessions { get; set; } = new List<AuthSession>();
    public Secret? CoolifyApiKeySecret { get; set; }
    public NotificationSettings? NotificationSettings { get; set; }
    public ICollection<PitrGap> PitrGaps { get; set; } = new List<PitrGap>();

}
