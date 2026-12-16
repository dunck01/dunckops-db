using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Security;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Interfaces.Adapters;
using DunckOps.Domain.Exceptions;
using MediatR;

namespace DunckOps.Application.Queries.SqlClient;

public record GetDatabaseSchemaQuery(Guid CompanyId, Guid UserId, Guid DatabaseId) : IRequest<GetDatabaseSchemaResultDto>;

public record GetDatabaseSchemaResultDto(
    List<GetDatabaseSchemaTableDto> Schema
);

public record GetDatabaseSchemaTableDto(
    string Schema,
    string Name,
    string Type,
    List<GetDatabaseSchemaColumnDto> Columns
);

public record GetDatabaseSchemaColumnDto(
    string Name,
    string Type,
    bool Nullable,
    string? Default,
    bool IsPrimaryKey
);

public class GetDatabaseSchemaQueryHandler : IRequestHandler<GetDatabaseSchemaQuery, GetDatabaseSchemaResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IControlPlaneOrchestrator _orchestrator;
    private readonly IEngineAdapterRegistry _engineAdapterRegistry;

    public GetDatabaseSchemaQueryHandler(IApplicationDbContext context, IAuthorizationService authorizationService, IControlPlaneOrchestrator orchestrator, IEngineAdapterRegistry engineAdapterRegistry)
    {
        _context = context;
        _authorizationService = authorizationService;
        _orchestrator = orchestrator;
        _engineAdapterRegistry = engineAdapterRegistry;
    }

    public async Task<GetDatabaseSchemaResultDto> Handle(GetDatabaseSchemaQuery request, CancellationToken cancellationToken)
    {
        var database = await _authorizationService.AssertDatabasePermissionAsync(request.CompanyId, request.UserId, request.DatabaseId, PermissionNames.DataRead, cancellationToken);

        if (database == null) throw new NotFoundException("Database not found or forbidden");

        var capabilities = _engineAdapterRegistry.GetStaticCapabilities(database.Engine);
        DunckOps.Application.Common.EngineCapabilityGuard.Require(capabilities.SupportsSchemaBrowser, capabilities, "O navegador de schema não está disponível para esta engine.", "The schema browser is not available for this engine.", "schema_browser.engine_not_supported");

        var result = await _orchestrator.GetDatabaseSchemaAsync(database, cancellationToken);

        if (!result.Success || result.Schema == null)
        {
            throw new BusinessException(result.Error ?? "Failed to retrieve schema");
        }

        var schema = result.Schema.Select(t => new GetDatabaseSchemaTableDto(
            t.Schema,
            t.Name,
            t.Type,
            t.Columns.Select(c => new GetDatabaseSchemaColumnDto(
                c.Name,
                c.DataType,
                c.IsNullable,
                c.DefaultValue,
                c.IsPrimaryKey
            )).ToList()
        )).ToList();

        return new GetDatabaseSchemaResultDto(schema);
    }
}
