using System;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Queries.Jobs;
using Microsoft.Extensions.Logging;

namespace DunckOps.Infrastructure.Services;

public class LoggingJobLogPublisher : IJobLogPublisher
{
    private readonly ILogger<LoggingJobLogPublisher> _logger;

    public LoggingJobLogPublisher(ILogger<LoggingJobLogPublisher> logger)
    {
        _logger = logger;
    }

    public Task PublishLogAsync(Guid jobId, JobLogEventDto logEvent)
    {
        _logger.LogInformation("Job {JobId} Log [{Level}]: {Message} {Metadata}", 
            jobId, logEvent.LogLevel, logEvent.Message, logEvent.MetadataJson);
        return Task.CompletedTask;
    }

    public Task PublishJobStatusAsync(Guid jobId, string status, DateTime? completedAt = null, int? durationMs = null)
    {
        _logger.LogInformation("Job {JobId} Status Updated: {Status} (CompletedAt: {CompletedAt}, Duration: {DurationMs}ms)", 
            jobId, status, completedAt, durationMs);
        return Task.CompletedTask;
    }
}
