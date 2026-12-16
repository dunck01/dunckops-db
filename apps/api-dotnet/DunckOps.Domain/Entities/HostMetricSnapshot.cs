using System;
using System.Collections.Generic;

namespace DunckOps.Domain.Entities;

public class HostMetricSnapshot : Entity
{
    public Guid CompanyId { get; set; }
    public double CpuUsage { get; set; }
    public long MemoryTotal { get; set; }
    public long MemoryUsed { get; set; }
    public long MemoryFree { get; set; }
    public long DiskTotal { get; set; }
    public long DiskUsed { get; set; }
    public long DiskFree { get; set; }
    public DateTime CollectedAt { get; set; }
    public Company Company { get; set; }
}
