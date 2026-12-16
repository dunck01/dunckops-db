using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using MediatR;

namespace DunckOps.Application.Queries.ControlPlane;

public record GetDetectedDatabaseConfigQuery(Guid CompanyId, Guid UserId, string ContainerId) : IRequest<DetectedDatabaseConfigDto>;

public class GetDetectedDatabaseConfigQueryHandler : IRequestHandler<GetDetectedDatabaseConfigQuery, DetectedDatabaseConfigDto>
{
    private readonly IDockerAgentRunner _dockerAgentRunner;
    private readonly IAuthorizationService _authorizationService;

    public GetDetectedDatabaseConfigQueryHandler(IDockerAgentRunner dockerAgentRunner, IAuthorizationService authorizationService)
    {
        _dockerAgentRunner = dockerAgentRunner;
        _authorizationService = authorizationService;
    }

    public async Task<DetectedDatabaseConfigDto> Handle(GetDetectedDatabaseConfigQuery request, CancellationToken cancellationToken)
    {
        // Apenas admins ou owners podem fazer a descoberta automática de containers
        if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
        {
            throw new ForbiddenException(LocalizedText.Select("Você não tem permissão para realizar a detecção de containers.", "You do not have permission to detect containers."));
        }

        var env = await _dockerAgentRunner.GetContainerEnvAsync(request.ContainerId, cancellationToken);
        
        return DatabaseConfigDetector.DetectFromEnv(env);
    }
}
