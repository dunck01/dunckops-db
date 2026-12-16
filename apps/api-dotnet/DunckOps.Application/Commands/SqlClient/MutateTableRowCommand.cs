using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Common.Security;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Exceptions;
using DunckOps.Application.Interfaces.Adapters;
using MediatR;

namespace DunckOps.Application.Commands.SqlClient;

public record MutateTableRowCommand(
    Guid CompanyId,
    Guid UserId,
    Guid DatabaseId,
    string Operation,
    string Schema,
    string Table,
    Dictionary<string, object?> Key,
    Dictionary<string, object?> Values,
    string? RequestIpAddress = null,
    string? RequestUserAgent = null
) : IRequest<MutateTableRowResultDto>, IAuditableCommand
{
    public string ActionName => $"sql_client.table_row.{Operation}";
    public string EntityType => "DatabaseInstance";
    public Guid? EntityId => DatabaseId;
    public string? IpAddress => RequestIpAddress;
    public string? UserAgent => RequestUserAgent;
    public object AuditMetadata => new
    {
        Operation,
        Schema,
        Table,
        KeyColumns = Key.Keys.OrderBy(name => name).ToArray(),
        ChangedColumns = Values.Keys.OrderBy(name => name).ToArray()
    };
    public object? AuditResultMetadata(object? response) => response is MutateTableRowResultDto result
        ? new { result.AffectedRows }
        : null;
}

public record MutateTableRowResultDto(int AffectedRows);

public class MutateTableRowCommandHandler : IRequestHandler<MutateTableRowCommand, MutateTableRowResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IControlPlaneOrchestrator _orchestrator;
    private readonly IEngineAdapterRegistry _engineAdapterRegistry;

    public MutateTableRowCommandHandler(
        IApplicationDbContext context,
        IAuthorizationService authorizationService,
        IControlPlaneOrchestrator orchestrator,
        IEngineAdapterRegistry engineAdapterRegistry)
    {
        _context = context;
        _authorizationService = authorizationService;
        _orchestrator = orchestrator;
        _engineAdapterRegistry = engineAdapterRegistry;
    }

    public async Task<MutateTableRowResultDto> Handle(MutateTableRowCommand request, CancellationToken cancellationToken)
    {
        var database = await _authorizationService.AssertDatabasePermissionAsync(request.CompanyId, request.UserId, request.DatabaseId, PermissionNames.DataWrite, cancellationToken);
        if (database == null) throw new NotFoundException("Database not found or forbidden");

        var capabilities = _engineAdapterRegistry.GetStaticCapabilities(database.Engine);
        DunckOps.Application.Common.EngineCapabilityGuard.Require(capabilities.SupportsSqlClient, capabilities, "O cliente de consultas não está disponível para esta engine.", "The query client is not available for this engine.", "sql_client.engine_not_supported");

        var auditIntent = new DunckOps.Domain.Entities.AuditLog
        {
            CompanyId = request.CompanyId,
            UserId = request.UserId,
            EntityType = "DatabaseInstance",
            EntityId = request.DatabaseId,
            Action = "sql_client.table_row.attempt",
            IpAddress = request.RequestIpAddress,
            UserAgent = request.RequestUserAgent,
            Metadata = System.Text.Json.JsonSerializer.Serialize(request.AuditMetadata)
        };
        _context.AuditLogs.Add(auditIntent);
        await _context.SaveChangesAsync(cancellationToken);

        var result = request.Operation switch
        {
            "update" => await _orchestrator.UpdateTableRowAsync(database, request.Schema, request.Table, request.Key, request.Values, cancellationToken),
            "insert" => await _orchestrator.InsertTableRowAsync(database, request.Schema, request.Table, request.Values, cancellationToken),
            "delete" => await _orchestrator.DeleteTableRowAsync(database, request.Schema, request.Table, request.Key, cancellationToken),
            "duplicate" => await _orchestrator.DuplicateTableRowAsync(database, request.Schema, request.Table, request.Key, cancellationToken),
            _ => throw new BusinessException("Unsupported table row operation.")
        };

        if (!result.Success)
        {
            throw new BusinessException(result.Error ?? "Table row mutation failed");
        }

        return new MutateTableRowResultDto(result.AffectedRows);
    }
}
