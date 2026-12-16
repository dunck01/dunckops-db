using System;
using System.Collections.Generic;

namespace DunckOps.Domain.Entities;

public class JobExecution : Entity
{
    public Guid CompanyId { get; set; }
    public Guid? ProjectId { get; set; }
    public string Type { get; set; } = string.Empty; // "Backup", "Restore", "HttpWebhook", "CustomScript"
    public Enums.JobStatus Status { get; set; }
    public string QueueName { get; set; } = "default"; // "critical", "default", etc.
    public string? PayloadJson { get; set; }
    public string? ResultJson { get; set; }
    public string? ErrorMessage { get; set; }
    public int RetryCount { get; set; }
    public int MaxRetries { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }

    // Navigational properties
    public Company Company { get; set; } = null!;
    public Project? Project { get; set; }
    public ICollection<JobLogEvent> LogEvents { get; set; } = new List<JobLogEvent>();
}
