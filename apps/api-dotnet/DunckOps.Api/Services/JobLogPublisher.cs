using System;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Queries.Jobs;
using DunckOps.Api.Hubs;
using Microsoft.AspNetCore.SignalR;

namespace DunckOps.Api.Services;

public class JobLogPublisher : IJobLogPublisher
{
    private readonly IHubContext<JobLogHub> _hubContext;

    public JobLogPublisher(IHubContext<JobLogHub> hubContext)
    {
        _hubContext = hubContext;
    }

    public async Task PublishLogAsync(Guid jobId, JobLogEventDto logEvent)
    {
        // Broadcasts the structured log event to clients in the specific jobId group
        await _hubContext.Clients.Group(jobId.ToString())
            .SendAsync("ReceiveLogEvent", logEvent);
    }

    public async Task PublishJobStatusAsync(Guid jobId, string status, DateTime? completedAt = null, int? durationMs = null)
    {
        // Broadcasts the updated job status and times to clients in the group
        await _hubContext.Clients.Group(jobId.ToString())
            .SendAsync("ReceiveJobStatus", new { jobId, status, completedAt, durationMs });
    }
}
