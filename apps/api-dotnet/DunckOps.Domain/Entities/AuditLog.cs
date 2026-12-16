using System;
using System.Collections.Generic;

namespace DunckOps.Domain.Entities;

public class AuditLog : Entity
{
    public Guid? CompanyId { get; set; }
    public Guid? ProjectId { get; set; }
    public Guid? UserId { get; set; }
    public Guid? ApiKeyId { get; set; }
    public string Action { get; set; }
    public string EntityType { get; set; }
    public Guid? EntityId { get; set; }
    public string? Metadata { get; set; }
    public string? IpAddress { get; set; }
    public string? UserAgent { get; set; }
    public string? Hash { get; set; }
    public string? PreviousHash { get; set; }

    public void EnsureCreatedAfter(DateTime previousTimestampUtc)
    {
        if (CreatedAt <= previousTimestampUtc)
        {
            CreatedAt = previousTimestampUtc.AddTicks(1);
        }
    }

    public Company? Company { get; set; }
    public User? User { get; set; }
    public ApiKey? ApiKey { get; set; }
    public Project? Project { get; set; }
}
