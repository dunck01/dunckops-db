using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Queries.ControlPlane;
using MediatR;

namespace DunckOps.Application.Commands.ControlPlane;

// Returns the installation to the previous release kept on the server (the agent runs the installation's rollback.sh).
// RestoreControlDb is the second, explicit step when the newer release changed the control-database schema: the
// control database returns to its pre-update backup, losing what was recorded after the update.
public record TriggerSystemRollbackCommand(Guid CompanyId, Guid UserId, string TargetVersion, bool RestoreControlDb)
    : IRequest<SystemUpdateOperationDto>, IAuditableCommand
{
    public string ActionName => "system.rollback_requested";
    public string EntityType => "SystemUpdate";
    public Guid? EntityId => null;
    public object AuditMetadata => new { TargetVersion, RestoreControlDb };
}

public class TriggerSystemRollbackCommandHandler(IAuthorizationService authorizationService, IDockerAgentRunner dockerAgentRunner, IMediator mediator)
    : IRequestHandler<TriggerSystemRollbackCommand, SystemUpdateOperationDto>
{
    public async Task<SystemUpdateOperationDto> Handle(TriggerSystemRollbackCommand request, CancellationToken cancellationToken)
    {
        // Owner only: a rollback restarts the whole platform and may return the control database to an older state.
        if (!await authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "owner", cancellationToken))
            throw new ForbiddenException(LocalizedText.Select("Somente o owner pode voltar a plataforma para a versão anterior.", "Only the owner can return the platform to the previous release."));

        var status = await mediator.Send(new GetUpdateStatusQuery(request.CompanyId, request.UserId), cancellationToken);
        if (status.RollbackVersion is null || status.RollbackVersion != request.TargetVersion)
            throw new ConflictException(LocalizedText.Select("A versão anterior mudou ou não está mais disponível neste servidor. Atualize a página.", "The previous release changed or is no longer available on this server. Reload the page."), "system.rollback_target_not_available");
        return await dockerAgentRunner.TriggerSystemRollbackAsync(request.TargetVersion, request.RestoreControlDb, cancellationToken);
    }
}
