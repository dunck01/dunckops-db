using System;

namespace DunckOps.Domain.Entities;

public class DockerAuditLog : Entity
{
    public Guid? ServerId { get; set; }
    public Server? Server { get; set; }
    public string Action { get; set; }
    public string Command { get; set; }
    public string? ContainerId { get; set; }
    public string? Output { get; set; }
    public bool Success { get; set; }
    public string? ErrorMessage { get; set; }
    public Guid? PerformedByUserId { get; set; }
    public User? PerformedByUser { get; set; }
}
