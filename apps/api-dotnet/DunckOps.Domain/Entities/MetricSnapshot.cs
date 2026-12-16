using System;
using System.Collections.Generic;

namespace DunckOps.Domain.Entities;

public class MetricSnapshot : Entity
{
    public Guid CompanyId { get; set; }
    public Guid DatabaseInstanceId { get; set; }
    public int Connections { get; set; }
    public long DatabaseSizeBytes { get; set; }
    public int ArchivedWalCount { get; set; }
    public long ArchivedWalBytes { get; set; }
    public int FailedWalCount { get; set; }
    public DateTime? LastArchivedAt { get; set; }
    public DateTime CollectedAt { get; set; }
    public double CacheHitRatio { get; set; }
    public int Deadlocks { get; set; }
    public int LongRunningTxCount { get; set; }
    public int IdleInTxCount { get; set; }
    public long TempFilesBytes { get; set; }
    public Company Company { get; set; }
    public DatabaseInstance DatabaseInstance { get; set; }
}
