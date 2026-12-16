using System;

namespace DunckOps.Domain.Entities;

public class PitrGap : Entity
{
    public Guid CompanyId { get; set; }
    public Guid DatabaseInstanceId { get; set; }
    
    public DateTime StartAt { get; set; }
    public DateTime EndAt { get; set; }
    public string Reason { get; set; }

    // Relations
    public Company Company { get; set; }
    public DatabaseInstance DatabaseInstance { get; set; }
}
