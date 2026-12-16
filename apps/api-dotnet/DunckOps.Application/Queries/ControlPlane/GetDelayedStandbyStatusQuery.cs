using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Common.Security;
using DunckOps.Application.DTOs;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.ControlPlane;

public record GetDelayedStandbyStatusQuery(Guid CompanyId, Guid UserId, Guid DatabaseId) : IRequest<DelayedStandbyStatusDto>;

public class GetDelayedStandbyStatusQueryHandler : IRequestHandler<GetDelayedStandbyStatusQuery, DelayedStandbyStatusDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IDockerAgentRunner _dockerAgentRunner;

    public GetDelayedStandbyStatusQueryHandler(
        IApplicationDbContext context,
        IAuthorizationService authorizationService,
        IDockerAgentRunner dockerAgentRunner)
    {
        _context = context;
        _authorizationService = authorizationService;
        _dockerAgentRunner = dockerAgentRunner;
    }

    public async Task<DelayedStandbyStatusDto> Handle(GetDelayedStandbyStatusQuery request, CancellationToken cancellationToken)
    {
        var database = await _authorizationService.AssertDatabasePermissionAsync(
            request.CompanyId,
            request.UserId,
            request.DatabaseId,
            PermissionNames.DatabaseView,
            cancellationToken);

        if (database == null)
        {
            throw new NotFoundException("Banco de dados não encontrado ou sem permissão.", "database.not_found");
        }

        var canManageStandby = await _authorizationService.AssertDatabasePermissionAsync(
            request.CompanyId, request.UserId, request.DatabaseId, PermissionNames.StandbyManage, cancellationToken);
        var canPromoteStandby = await _authorizationService.AssertDatabasePermissionAsync(
            request.CompanyId, request.UserId, request.DatabaseId, PermissionNames.StandbyPromote, cancellationToken);
        if (canManageStandby == null && canPromoteStandby == null)
        {
            throw new NotFoundException("Banco de dados não encontrado ou sem permissão.", "database.not_found");
        }

        List<DatabaseInstance> standbys;
        Guid primaryId;

        if (database.IsDelayedStandby)
        {
            primaryId = database.ClonedFromId ?? database.LineageRootId ?? database.Id;
            if (await _authorizationService.AssertDatabasePermissionAsync(
                    request.CompanyId, request.UserId, primaryId, PermissionNames.DatabaseView, cancellationToken) == null)
            {
                throw new NotFoundException("Banco de dados não encontrado ou sem permissão.", "database.not_found");
            }
            standbys = new List<DatabaseInstance> { database };
        }
        else
        {
            primaryId = database.Id;
            standbys = await _context.DatabaseInstances
                .Where(d =>
                    d.CompanyId == request.CompanyId &&
                    d.ClonedFromId == database.Id &&
                    d.BranchRole == DatabaseBranchRole.DelayedStandby &&
                    d.IsActive)
                .OrderBy(d => d.CreatedAt)
                .ToListAsync(cancellationToken);
            var accessibleStandbys = new List<DatabaseInstance>();
            foreach (var standby in standbys)
            {
                var canView = await _authorizationService.AssertDatabasePermissionAsync(
                    request.CompanyId, request.UserId, standby.Id, PermissionNames.DatabaseView, cancellationToken);
                var canManage = await _authorizationService.AssertDatabasePermissionAsync(
                    request.CompanyId, request.UserId, standby.Id, PermissionNames.StandbyManage, cancellationToken);
                var canPromote = await _authorizationService.AssertDatabasePermissionAsync(
                    request.CompanyId, request.UserId, standby.Id, PermissionNames.StandbyPromote, cancellationToken);
                if (canView != null && (canManage != null || canPromote != null))
                    accessibleStandbys.Add(standby);
            }
            standbys = accessibleStandbys;
        }

        var items = new List<DelayedStandbyItemDto>();
        foreach (var standby in standbys)
        {
            items.Add(await MapStandbyAsync(standby, cancellationToken));
        }

        return new DelayedStandbyStatusDto(primaryId, items);
    }

    private async Task<DelayedStandbyItemDto> MapStandbyAsync(DatabaseInstance standby, CancellationToken cancellationToken)
    {
        var applyDelaySeconds = standby.ApplyDelaySeconds ?? DelayedStandbyLimits.AllowedDelaySeconds[3];
        var status = standby.ReplayPaused ? "paused" : "replaying";
        var inRecovery = true;
        DateTime? lastReplayAt = null;
        string? replayLsn = null;
        string? configuredDelay = DelayedStandbyLimits.ToPostgresInterval(applyDelaySeconds);
        int? lagSeconds = null;

        try
        {
            var live = await _dockerAgentRunner.GetPostgresStandbyStatusAsync(standby.Name, cancellationToken);
            inRecovery = live.InRecovery;
            lastReplayAt = live.LastReplayAt;
            replayLsn = live.ReplayLsn;
            configuredDelay = string.IsNullOrWhiteSpace(live.ApplyDelay) ? configuredDelay : live.ApplyDelay;
            lagSeconds = live.LagSeconds;
            if (!live.InRecovery)
            {
                status = "promoted";
            }
            else if (live.ReplayPaused || standby.ReplayPaused)
            {
                status = "paused";
            }
        }
        catch
        {
            status = "unavailable";
            inRecovery = true;
        }

        return new DelayedStandbyItemDto(
            standby.Id,
            standby.Name,
            applyDelaySeconds,
            standby.ReplayPaused,
            standby.ReplayPausedAt,
            inRecovery,
            lastReplayAt,
            replayLsn,
            lagSeconds,
            configuredDelay,
            status);
    }
}
