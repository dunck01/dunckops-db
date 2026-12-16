using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using MediatR;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Application.Queries.ControlPlane;

public record GetPostgresRuntimeVersionsQuery(Guid CompanyId, Guid UserId) : IRequest<IReadOnlyList<PostgresRuntimeVersionDto>>;

public class GetPostgresRuntimeVersionsQueryHandler : IRequestHandler<GetPostgresRuntimeVersionsQuery, IReadOnlyList<PostgresRuntimeVersionDto>>
{
    private readonly IDockerAgentRunner _dockerAgentRunner;
    private readonly IAuthorizationService _authorizationService;

    public GetPostgresRuntimeVersionsQueryHandler(IDockerAgentRunner dockerAgentRunner, IAuthorizationService authorizationService)
    {
        _dockerAgentRunner = dockerAgentRunner;
        _authorizationService = authorizationService;
    }

    public async Task<IReadOnlyList<PostgresRuntimeVersionDto>> Handle(GetPostgresRuntimeVersionsQuery request, CancellationToken cancellationToken)
    {
        if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
        {
            throw new ForbiddenException(LocalizedText.Select("Você não tem permissão para listar versões PostgreSQL.", "You do not have permission to list PostgreSQL versions."));
        }

        return await _dockerAgentRunner.GetPostgresRuntimeVersionsAsync(cancellationToken);
    }
}
