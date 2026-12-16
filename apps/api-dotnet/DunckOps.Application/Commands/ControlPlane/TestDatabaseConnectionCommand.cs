using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Interfaces.Adapters;
using DunckOps.Domain.Models;
using DunckOps.Domain.Enums;
using MediatR;
using DunckOps.Application.DTOs;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

public record TestDatabaseConnectionCommand(Guid CompanyId, Guid UserId, Guid DatabaseId) : IRequest<TestDatabaseResultDto>;

public record TestDatabaseResultDto(bool Success, string? Error, DatabaseInstanceDto DatabaseInstance,
    string? ErrorCode = null, DunckOps.Domain.Models.EnginePreflightResult? Preflight = null);

public class TestDatabaseConnectionCommandHandler : IRequestHandler<TestDatabaseConnectionCommand, TestDatabaseResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IEngineAdapterRegistry _engineAdapterRegistry;

    public TestDatabaseConnectionCommandHandler(IApplicationDbContext context, IAuthorizationService authorizationService, IEngineAdapterRegistry engineAdapterRegistry)
    {
        _context = context;
        _authorizationService = authorizationService;
        _engineAdapterRegistry = engineAdapterRegistry;
    }

    public async Task<TestDatabaseResultDto> Handle(TestDatabaseConnectionCommand request, CancellationToken cancellationToken)
    {
        var database = await _authorizationService.AssertDatabasePermissionAsync(request.CompanyId, request.UserId, request.DatabaseId, "test_connection", cancellationToken);

        if (database == null) throw new NotFoundException("Database not found or forbidden");
        DunckOps.Application.Common.Helpers.ProvisionedDatabaseEndpoint.RejectRemoteDirectConnection(database);

        var preflight = await _engineAdapterRegistry.GetPreflight(database.Engine).RunAsync(database, cancellationToken);
        var capabilities = EngineCapabilities.FromPreflight(database.Engine, preflight);
        var success = preflight.Success;

        database.UpdateStatus(success ? HealthStatus.Healthy : HealthStatus.Unreachable);

        _context.DatabaseInstances.Update(database);
        await _context.SaveChangesAsync(cancellationToken);

        var dto = new DatabaseInstanceDto(
            Id: database.Id,
            ProjectId: database.ProjectId,
            ServerId: database.ServerId,
            Name: database.Name,
            Engine: database.Engine.ToString().ToLower(),
            Version: database.Version,
            Host: database.Host ?? "",
            Port: database.Port,
            DatabaseName: database.DatabaseName ?? "",
            Status: database.Status.ToString().ToLower(),
            Provider: database.Provider.ToString().ToLower(),
            StorageConfigId: database.StorageConfigId,
            IsClone: database.IsClone,
            IsTemporary: database.IsTemporary,
            ClonedFromId: database.ClonedFromId,
            LineageRootId: database.LineageRootId,
            IsDefaultBranch: database.IsDefaultBranch,
            IsProtectedBranch: database.IsProtectedBranch,
            BranchRole: database.BranchRole.ToString().ToLower(),
            ComputeProfile: database.ComputeProfile.ToString().ToLower(),
            PromotedFromId: database.PromotedFromId,
            PromotedAt: database.PromotedAt,
            CreatedAt: database.CreatedAt,
            UpdatedAt: database.UpdatedAt,
            Capabilities: capabilities,
            BackupEncryptionEnabled: database.BackupEncryptionSecretId.HasValue
        );

        return new TestDatabaseResultDto(success, success ? null : preflight?.Message ??
            DunckOps.Application.Common.Helpers.LocalizedText.Select("Não foi possível validar a conexão.", "Unable to validate the connection."), dto,
            success ? null : preflight?.ErrorCode ?? "connection.failed", preflight);
    }
}
