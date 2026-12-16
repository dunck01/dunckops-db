using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Common.Security;
using DunckOps.Application.DTOs;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

public record PauseDelayedStandbyCommand(Guid CompanyId, Guid UserId, Guid DatabaseId) : IRequest<DelayedStandbyActionResultDto>;
public record ResumeDelayedStandbyCommand(Guid CompanyId, Guid UserId, Guid DatabaseId) : IRequest<DelayedStandbyActionResultDto>;
public record UpdateDelayedStandbyDelayCommand(Guid CompanyId, Guid UserId, Guid DatabaseId, int ApplyDelaySeconds) : IRequest<DelayedStandbyActionResultDto>;
public record PromoteDelayedStandbyCommand(Guid CompanyId, Guid UserId, Guid DatabaseId, string? RecoveryTargetTime = null, bool CatchUp = false) : IRequest<PromoteDatabaseBranchResultDto>;

public class PauseDelayedStandbyCommandHandler : IRequestHandler<PauseDelayedStandbyCommand, DelayedStandbyActionResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IDockerAgentRunner _dockerAgentRunner;

    public PauseDelayedStandbyCommandHandler(
        IApplicationDbContext context,
        IAuthorizationService authorizationService,
        IDockerAgentRunner dockerAgentRunner)
    {
        _context = context;
        _authorizationService = authorizationService;
        _dockerAgentRunner = dockerAgentRunner;
    }

    public async Task<DelayedStandbyActionResultDto> Handle(PauseDelayedStandbyCommand request, CancellationToken cancellationToken)
    {
        var standby = await DelayedStandbyCommandGuard.LoadStandbyAsync(_authorizationService, request.CompanyId, request.UserId, request.DatabaseId, PermissionNames.StandbyManage, cancellationToken);
        await _dockerAgentRunner.PausePostgresStandbyAsync(standby.Name, cancellationToken);
        standby.PauseReplay();
        await _context.SaveChangesAsync(cancellationToken);
        return new DelayedStandbyActionResultDto(
            true,
            LocalizedText.Select("Replay congelado. O espelho não aplica WAL novo até você retomar ou promover.", "Replay frozen. The mirror will not apply new WAL until you resume or promote it."));
    }
}

public class ResumeDelayedStandbyCommandHandler : IRequestHandler<ResumeDelayedStandbyCommand, DelayedStandbyActionResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IDockerAgentRunner _dockerAgentRunner;

    public ResumeDelayedStandbyCommandHandler(
        IApplicationDbContext context,
        IAuthorizationService authorizationService,
        IDockerAgentRunner dockerAgentRunner)
    {
        _context = context;
        _authorizationService = authorizationService;
        _dockerAgentRunner = dockerAgentRunner;
    }

    public async Task<DelayedStandbyActionResultDto> Handle(ResumeDelayedStandbyCommand request, CancellationToken cancellationToken)
    {
        var standby = await DelayedStandbyCommandGuard.LoadStandbyAsync(_authorizationService, request.CompanyId, request.UserId, request.DatabaseId, PermissionNames.StandbyManage, cancellationToken);
        await _dockerAgentRunner.ResumePostgresStandbyAsync(standby.Name, cancellationToken);
        standby.ResumeReplay();
        await _context.SaveChangesAsync(cancellationToken);
        return new DelayedStandbyActionResultDto(
            true,
            LocalizedText.Select("Replay retomado. O espelho volta a aplicar WAL com o atraso configurado.", "Replay resumed. The mirror replays WAL with the configured delay."));
    }
}

public class UpdateDelayedStandbyDelayCommandHandler : IRequestHandler<UpdateDelayedStandbyDelayCommand, DelayedStandbyActionResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IDockerAgentRunner _dockerAgentRunner;

    public UpdateDelayedStandbyDelayCommandHandler(
        IApplicationDbContext context,
        IAuthorizationService authorizationService,
        IDockerAgentRunner dockerAgentRunner)
    {
        _context = context;
        _authorizationService = authorizationService;
        _dockerAgentRunner = dockerAgentRunner;
    }

    public async Task<DelayedStandbyActionResultDto> Handle(UpdateDelayedStandbyDelayCommand request, CancellationToken cancellationToken)
    {
        DelayedStandbyLimits.EnsureAllowed(request.ApplyDelaySeconds);
        var standby = await DelayedStandbyCommandGuard.LoadStandbyAsync(_authorizationService, request.CompanyId, request.UserId, request.DatabaseId, PermissionNames.StandbyManage, cancellationToken);
        await _dockerAgentRunner.UpdatePostgresStandbyDelayAsync(
            standby.Name,
            DelayedStandbyLimits.ToPostgresInterval(request.ApplyDelaySeconds),
            cancellationToken);
        standby.SetApplyDelay(request.ApplyDelaySeconds);
        await _context.SaveChangesAsync(cancellationToken);
        return new DelayedStandbyActionResultDto(
            true,
            LocalizedText.Select($"Atraso atualizado para {DelayedStandbyLimits.ToDisplay(request.ApplyDelaySeconds)}.", $"Delay updated to {DelayedStandbyLimits.ToDisplay(request.ApplyDelaySeconds)}."));
    }
}

public class PromoteDelayedStandbyCommandHandler : IRequestHandler<PromoteDelayedStandbyCommand, PromoteDatabaseBranchResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IDockerAgentRunner _dockerAgentRunner;
    private readonly IMediator _mediator;

    public PromoteDelayedStandbyCommandHandler(
        IApplicationDbContext context,
        IAuthorizationService authorizationService,
        IDockerAgentRunner dockerAgentRunner,
        IMediator mediator)
    {
        _context = context;
        _authorizationService = authorizationService;
        _dockerAgentRunner = dockerAgentRunner;
        _mediator = mediator;
    }

    public async Task<PromoteDatabaseBranchResultDto> Handle(PromoteDelayedStandbyCommand request, CancellationToken cancellationToken)
    {
        var standby = await _authorizationService.AssertDatabasePermissionAsync(
            request.CompanyId,
            request.UserId,
            request.DatabaseId,
            PermissionNames.StandbyPromote,
            cancellationToken);
        if (standby == null)
        {
            throw new NotFoundException("Banco de dados não encontrado ou sem permissão.", "database.not_found");
        }

        if (!standby.IsDelayedStandby)
        {
            throw new BusinessException(LocalizedText.Select("Este banco não é um espelho com atraso.", "This database is not a delayed mirror."), "delayed_standby.not_standby");
        }

        await DatabaseBranchPromotionGuard.AssertCurrentPrimaryPermissionAsync(
            _context,
            _authorizationService,
            request.CompanyId,
            request.UserId,
            standby,
            cancellationToken);

        string? recoveryTargetTime = null;
        if (!request.CatchUp && !string.IsNullOrWhiteSpace(request.RecoveryTargetTime))
        {
            if (!DateTime.TryParse(request.RecoveryTargetTime, out var parsed))
            {
                throw new BusinessException(LocalizedText.Select("Informe um instante válido para promover o espelho.", "Enter a valid instant to promote the mirror."), "delayed_standby.invalid_target_time");
            }

            recoveryTargetTime = parsed.ToUniversalTime().ToString("o");
        }

        await _dockerAgentRunner.PromotePostgresStandbyAsync(standby.Name, recoveryTargetTime, request.CatchUp, cancellationToken);
        standby.ResumeReplay();
        await _context.SaveChangesAsync(cancellationToken);

        return await _mediator.Send(new PromoteDatabaseBranchCommand(request.CompanyId, request.UserId, request.DatabaseId), cancellationToken);
    }
}

internal static class DelayedStandbyCommandGuard
{
    public static async Task<DatabaseInstance> LoadStandbyAsync(
        IAuthorizationService authorizationService,
        Guid companyId,
        Guid userId,
        Guid databaseId,
        string permission,
        CancellationToken cancellationToken)
    {
        var database = await authorizationService.AssertDatabasePermissionAsync(companyId, userId, databaseId, permission, cancellationToken);
        if (database == null)
        {
            throw new NotFoundException("Banco de dados não encontrado ou sem permissão.", "database.not_found");
        }

        if (!database.IsDelayedStandby)
        {
            throw new BusinessException(LocalizedText.Select("Este banco não é um espelho com atraso.", "This database is not a delayed mirror."), "delayed_standby.not_standby");
        }

        return database;
    }
}
