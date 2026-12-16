using System;
using System.Collections.Generic;

namespace DunckOps.Domain.Entities;

public class Server : Entity
{
    public Guid CompanyId { get; set; }
    public string Name { get; set; }
    public string Host { get; set; }
    public int SshPort { get; set; }
    public string SshUser { get; set; }
    public Guid? SshKeySecretId { get; set; }
    public Guid? SshPasswordSecretId { get; set; }
    public string? HostKeyFingerprint { get; set; }
    public Enums.HealthStatus Status { get; set; }
    public DateTime? LastSeenAt { get; set; }
    public string? Metadata { get; set; }
    public string? WalgVersion { get; set; }
    public DateTime? PreparedAt { get; set; }
    public string? PgDataPath { get; set; }
    public string? PreparationStatus { get; set; }
    // Archived registrations keep agent/bootstrap evidence but leave lists, quotas and host uniqueness.
    public DateTime? ArchivedAt { get; set; }
    public Company Company { get; set; }
    public Secret? SshKeySecret { get; set; }
    public Secret? SshPasswordSecret { get; set; }
    public ICollection<DatabaseInstance> DatabaseInstances { get; set; } = new List<DatabaseInstance>();
}
