using System;

namespace DunckOps.Domain.Entities;

public class JobLogEvent : Entity
{
    public Guid JobExecutionId { get; set; }
    public string LogLevel { get; set; } = "Info"; // "Info", "Error", "Warn", "Debug"
    public string Message { get; set; } = string.Empty;
    public string? MetadataJson { get; set; }

    // Navigational properties
    public JobExecution JobExecution { get; set; } = null!;
}
