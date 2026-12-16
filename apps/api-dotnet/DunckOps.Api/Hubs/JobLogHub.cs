using System;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.SignalR;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Api.Hubs;

[Authorize]
public class JobLogHub : Hub
{
    private readonly IApplicationDbContext _context;

    public JobLogHub(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task JoinJobGroup(string jobId)
    {
        var companyClaim = Context.User?.Claims.FirstOrDefault(claim => claim.Type == "companyId")?.Value;
        if (!Guid.TryParse(companyClaim, out var companyId) || !Guid.TryParse(jobId, out var parsedJobId))
        {
            throw new HubException(LocalizedText.Select("Sessão ou job inválido.", "Invalid session or job."));
        }

        var canAccess = await _context.JobExecutions.AsNoTracking()
            .AnyAsync(item => item.Id == parsedJobId && item.CompanyId == companyId) ||
            await _context.Backups.AsNoTracking()
                .AnyAsync(item => item.Id == parsedJobId && item.CompanyId == companyId) ||
            await _context.RestoreJobs.AsNoTracking()
                .AnyAsync(item => item.Id == parsedJobId && item.CompanyId == companyId);
        if (!canAccess)
        {
            throw new HubException(LocalizedText.Select("Job não encontrado.", "Job not found."));
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, jobId);
    }

    public async Task LeaveJobGroup(string jobId)
    {
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, jobId);
    }
}
