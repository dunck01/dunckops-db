using System;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Api.Hubs;

[Authorize]
public class MonitoringHub : Hub
{
    public async Task JoinCompanyGroup(string companyId)
    {
        var authenticatedCompanyId = GetAuthenticatedCompanyId();
        if (!string.Equals(authenticatedCompanyId, companyId, StringComparison.OrdinalIgnoreCase))
        {
            throw new HubException("Acesso negado ao grupo de monitoramento solicitado.");
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, $"company_{authenticatedCompanyId}");
    }

    public async Task LeaveCompanyGroup(string companyId)
    {
        var authenticatedCompanyId = GetAuthenticatedCompanyId();
        if (!string.Equals(authenticatedCompanyId, companyId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"company_{authenticatedCompanyId}");
    }

    private string GetAuthenticatedCompanyId()
    {
        var companyId = Context.User?.FindFirst("companyId")?.Value
            ?? Context.User?.FindFirst(ClaimTypes.GroupSid)?.Value;

        if (!Guid.TryParse(companyId, out var parsedCompanyId) || parsedCompanyId == Guid.Empty)
        {
            throw new HubException(LocalizedText.Select("Sessão sem empresa válida para monitoramento.", "Session has no valid company for monitoring."));
        }

        return parsedCompanyId.ToString();
    }
}
