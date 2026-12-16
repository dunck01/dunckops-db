using System;
using System.Threading.Tasks;
using DunckOps.Application.Queries.Jobs;

namespace DunckOps.Application.Interfaces;

public interface IJobLogPublisher
{
    Task PublishLogAsync(Guid jobId, JobLogEventDto logEvent);
    Task PublishJobStatusAsync(Guid jobId, string status, DateTime? completedAt = null, int? durationMs = null);
}
