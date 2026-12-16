using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

public record RestartDatabaseCommand(Guid CompanyId, Guid UserId, Guid DatabaseId) : IRequest<RestartDatabaseResultDto>;

public record RestartDatabaseResultDto(bool Success, string? Message);

public class RestartDatabaseCommandHandler : IRequestHandler<RestartDatabaseCommand, RestartDatabaseResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IControlPlaneOrchestrator _orchestrator;

    public RestartDatabaseCommandHandler(IApplicationDbContext context, IAuthorizationService authorizationService, IControlPlaneOrchestrator orchestrator)
    {
        _context = context;
        _authorizationService = authorizationService;
        _orchestrator = orchestrator;
    }

    public async Task<RestartDatabaseResultDto> Handle(RestartDatabaseCommand request, CancellationToken cancellationToken)
    {
        var database = await _context.DatabaseInstances
            .FirstOrDefaultAsync(d => d.Id == request.DatabaseId && d.CompanyId == request.CompanyId, cancellationToken);

        if (database == null)
        {
            throw new NotFoundException("Database not found or forbidden");
        }

        if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
        {
            throw new ForbiddenException("Forbidden");
        }

        var result = await _orchestrator.RestartDatabaseContainerAsync(database, cancellationToken);

        return new RestartDatabaseResultDto(result.Success, result.Message ?? result.Error);
    }
}
