using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using MediatR;
using DunckOps.Application.Queries.ControlPlane;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Application.Commands.ControlPlane;

public record TriggerSystemUpdateCommand(Guid CompanyId, Guid UserId, string TargetVersion)
    : IRequest<SystemUpdateOperationDto>, IAuditableCommand
{
    public string ActionName => "system.update_requested";
    public string EntityType => "SystemUpdate";
    public Guid? EntityId => null;
    public object AuditMetadata => new { TargetVersion };
}

public class TriggerSystemUpdateCommandHandler : IRequestHandler<TriggerSystemUpdateCommand, SystemUpdateOperationDto>
{
    private readonly IAuthorizationService _authorizationService;
    private readonly IDockerAgentRunner _dockerAgentRunner;
    private readonly IMediator _mediator;

    public TriggerSystemUpdateCommandHandler(IAuthorizationService authorizationService, IDockerAgentRunner dockerAgentRunner, IMediator mediator)
    {
        _authorizationService = authorizationService;
        _dockerAgentRunner = dockerAgentRunner;
        _mediator = mediator;
    }

    public async Task<SystemUpdateOperationDto> Handle(TriggerSystemUpdateCommand request, CancellationToken cancellationToken)
    {
        if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
        {
            throw new ForbiddenException(LocalizedText.Select("Você não tem permissão para iniciar a atualização do sistema.", "You do not have permission to start the system update."));
        }

        var status = await _mediator.Send(new GetUpdateStatusQuery(request.CompanyId, request.UserId), cancellationToken);
        if (!status.UpdateAvailable || status.LatestVersion != request.TargetVersion)
            throw new ConflictException(DunckOps.Application.Common.Helpers.LocalizedText.Select("A versão aprovada mudou ou não está disponível. Verifique novamente.", "The approved version changed or is unavailable. Check again."), "system.target_not_available");
        return await _dockerAgentRunner.TriggerSystemUpdateAsync(request.TargetVersion, cancellationToken);
    }
}
