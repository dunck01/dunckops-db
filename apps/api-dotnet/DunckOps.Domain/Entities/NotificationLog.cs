using System;

namespace DunckOps.Domain.Entities;

public class NotificationLog : Entity
{
    public Guid CompanyId { get; set; }
    public Guid? AlertId { get; set; }
    public string Channel { get; set; } = string.Empty;
    public string Recipient { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty; // "success", "failed"
    public string? ErrorMessage { get; set; }
    public DateTime SentAt { get; set; }

    public Company Company { get; set; } = null!;
    public Alert? Alert { get; set; }

    public NotificationLog()
    {
        SentAt = DateTime.UtcNow;
    }
}
