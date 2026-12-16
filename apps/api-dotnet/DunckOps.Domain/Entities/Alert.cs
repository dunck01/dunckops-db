using System;
using System.Collections.Generic;

namespace DunckOps.Domain.Entities;

public class Alert : Entity
{
    public Guid CompanyId { get; set; }
    public Enums.AlertType Type { get; set; }
    public Enums.AlertSeverity Severity { get; set; }
    public string Message { get; set; }
    public string? MessageEn { get; set; }
    public string ResourceType { get; set; }
    public Guid ResourceId { get; set; }
    public DateTime? AcknowledgedAt { get; set; }
    public DateTime? ResolvedAt { get; set; }
    public string? ResolutionReason { get; set; }
    public Company Company { get; set; }
}
