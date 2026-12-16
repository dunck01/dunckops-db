using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Security;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Interfaces.Adapters;
using DunckOps.Domain.Exceptions;
using MediatR;
using DunckOps.Domain.Extensions;

namespace DunckOps.Application.Queries.Restores;

public record GetRestorePreviewQuery(
    Guid CompanyId,
    Guid UserId,
    Guid DatabaseInstanceId,
    string? RestorePoint,
    string? TargetDataDirectory
) : IRequest<GetRestorePreviewResultDto>;

public record GetRestorePreviewResultDto(
    RestorePreviewDetailDto Preview
);

public record RestorePreviewDetailDto(
    string Command,
    string? Recovery
);

public class GetRestorePreviewQueryHandler : IRequestHandler<GetRestorePreviewQuery, GetRestorePreviewResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IControlPlaneOrchestrator _orchestrator;
    private readonly IEngineAdapterRegistry _engineAdapterRegistry;

    public GetRestorePreviewQueryHandler(IApplicationDbContext context, IAuthorizationService authorizationService, IControlPlaneOrchestrator orchestrator, IEngineAdapterRegistry engineAdapterRegistry)
    {
        _context = context;
        _authorizationService = authorizationService;
        _orchestrator = orchestrator;
        _engineAdapterRegistry = engineAdapterRegistry;
    }

    public async Task<GetRestorePreviewResultDto> Handle(GetRestorePreviewQuery request, CancellationToken cancellationToken)
    {
        var database = await _authorizationService.AssertDatabasePermissionAsync(request.CompanyId, request.UserId, request.DatabaseInstanceId, PermissionNames.PitrRestore, cancellationToken);

        if (database == null) throw new NotFoundException("Database not found or forbidden");

        var capabilities = await _engineAdapterRegistry.GetAdapter(database.Engine).DetectCapabilitiesAsync(database, cancellationToken);
        if (!capabilities.SupportsCloneRestore && !capabilities.SupportsPitr)
        {
            throw new NotSupportedException("Restore is not supported for this database engine.");
        }

        var normalizedRestorePoint = DateTimeExtensions.NormalizeRestorePointForPostgres(request.RestorePoint);
        var result = await _orchestrator.GetRestorePreviewAsync(database, normalizedRestorePoint, request.TargetDataDirectory, cancellationToken);

        if (!result.Success)
        {
            throw new BusinessException(result.Error ?? "Failed to generate restore preview");
        }

        return new GetRestorePreviewResultDto(new RestorePreviewDetailDto(
            result.Command ?? "",
            result.Recovery
        ));
    }
}
