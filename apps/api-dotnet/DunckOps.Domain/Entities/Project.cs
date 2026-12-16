using System;
using System.Collections.Generic;

namespace DunckOps.Domain.Entities;

public class Project : Entity
{
    public Guid CompanyId { get; set; }
    public string Name { get; set; }
    public string Slug { get; set; }
    public string? Description { get; set; }
    public Enums.Environment Environment { get; set; }
    public Enums.HealthStatus Status { get; set; }
    public Company Company { get; set; }
    public ICollection<StorageConfig> StorageConfigs { get; set; } = new List<StorageConfig>();
    public ICollection<DatabaseInstance> Databases { get; set; } = new List<DatabaseInstance>();
    public ICollection<AuditLog> AuditLogs { get; set; } = new List<AuditLog>();
    public ICollection<BackupPolicy> BackupPolicies { get; set; } = new List<BackupPolicy>();
}
