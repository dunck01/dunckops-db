using System;

namespace DunckOps.Domain.Entities;

public class QueryPerformanceSnapshot : Entity
{
    public Guid CompanyId { get; set; }
    public Guid DatabaseInstanceId { get; set; }
    public string QueryHash { get; set; } = string.Empty;
    public string QueryText { get; set; } = string.Empty;
    public long Calls { get; set; }
    public double TotalTimeMs { get; set; }
    public double MeanTimeMs { get; set; }
    public double MaxTimeMs { get; set; }
    public double MinTimeMs { get; set; }
    public long Rows { get; set; }
    public long SharedBlksHit { get; set; }
    public long SharedBlksRead { get; set; }
    public double StddevTimeMs { get; set; }
    public DateTime CollectedAt { get; set; }
    
    public Company Company { get; set; } = null!;
    public DatabaseInstance DatabaseInstance { get; set; } = null!;
}
