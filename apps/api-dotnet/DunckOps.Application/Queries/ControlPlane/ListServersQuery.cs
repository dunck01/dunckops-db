using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Models;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.ControlPlane;

public record ListServersQuery(Guid CompanyId, int PageNumber = 1, int PageSize = 10) : IRequest<PagedResult<ServerDto>>;

public record ServerDto(
    Guid Id,
    string Name,
    string Host,
    int SshPort,
    string SshUser,
    string Status,
    System.DateTime? LastSeenAt,
    string? Metadata,
    string? WalgVersion,
    System.DateTime? PreparedAt,
    string? PgDataPath,
    string? PreparationStatus,
    System.DateTime CreatedAt,
    System.DateTime? UpdatedAt,
    string? BootstrapState = null,
    Guid? BootstrapOperationId = null,
    string? AgentState = null
);

public class ListServersQueryHandler : IRequestHandler<ListServersQuery, PagedResult<ServerDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly IServerBootstrapDbContext _bootstrapContext;
    private readonly IServerAgentDbContext? _agents;

    public ListServersQueryHandler(IApplicationDbContext context, IServerBootstrapDbContext bootstrapContext, IServerAgentDbContext? agents = null)
    {
        _context = context;
        _bootstrapContext = bootstrapContext;
        _agents = agents;
    }

    public async Task<PagedResult<ServerDto>> Handle(ListServersQuery request, CancellationToken cancellationToken)
    {
        var query = _context.Servers
            .AsNoTracking()
            .Where(s => s.CompanyId == request.CompanyId);

        var totalCount = await query.CountAsync(cancellationToken);

        var servers = await query
            .OrderByDescending(s => s.CreatedAt)
            .Skip((request.PageNumber - 1) * request.PageSize)
            .Take(request.PageSize)
            .ToListAsync(cancellationToken);

        var serverIds = servers.Select(s => s.Id).ToArray();
        var bootstraps = await _bootstrapContext.ServerBootstrapOperations.AsNoTracking()
            .Where(o => o.CompanyId == request.CompanyId && serverIds.Contains(o.ServerId))
            .OrderByDescending(o => o.CreatedAt).ThenByDescending(o => o.Id)
            .ToListAsync(cancellationToken);
        var latestByServer = bootstraps.GroupBy(o => o.ServerId).ToDictionary(g => g.Key, g => g.First());
        // Agent binding shown on the card: active (connected), pending (association started) or none.
        var agentStates = _agents == null ? new Dictionary<Guid, string>() : (await _agents.ServerAgentBindings.AsNoTracking()
                .Where(b => b.CompanyId == request.CompanyId && serverIds.Contains(b.ServerId) && b.IsActive && b.State != "revoked")
                .Select(b => new { b.ServerId, b.State })
                .ToListAsync(cancellationToken))
            .GroupBy(b => b.ServerId)
            .ToDictionary(g => g.Key, g => g.Any(b => b.State == "active") ? "active" : "pending");

        var items = servers.Select(s => new ServerDto(
            s.Id,
            s.Name,
            s.Host,
            s.SshPort,
            s.SshUser,
            s.Status.ToString().ToLower(),
            s.LastSeenAt,
            s.Metadata,
            s.WalgVersion,
            s.PreparedAt,
            s.PgDataPath,
            s.PreparationStatus,
            s.CreatedAt,
            s.UpdatedAt,
            latestByServer.TryGetValue(s.Id, out var bootstrap) ? ServerBootstrapGuard.ToClientState(bootstrap.State) : null,
            bootstrap?.Id,
            agentStates.TryGetValue(s.Id, out var agentState) ? agentState : null
        )).ToList();

        return new PagedResult<ServerDto>(items, totalCount, request.PageNumber, request.PageSize);
    }
}
