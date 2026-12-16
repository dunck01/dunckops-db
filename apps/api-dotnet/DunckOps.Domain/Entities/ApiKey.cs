using System;
using System.Collections.Generic;

namespace DunckOps.Domain.Entities;

public class ApiKey : Entity
{
    public Guid CompanyId { get; set; }
    public string Name { get; set; }
    public string Prefix { get; set; }
    public string KeyHash { get; set; }
    public Enums.CompanyRole Role { get; set; }
    public string? Permissions { get; set; }
    public Enums.ApiKeyStatus Status { get; set; }
    public DateTime? LastUsedAt { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    // The token acts as this member, capped at Role. Deactivating the user or member disables the token.
    public Guid? CreatedByUserId { get; set; }
    public Company Company { get; set; }
    public ICollection<AuditLog> AuditLogs { get; set; } = new List<AuditLog>();
}
