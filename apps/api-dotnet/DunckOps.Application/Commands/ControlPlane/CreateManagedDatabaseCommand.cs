using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Common.Helpers;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

public record CreateManagedDatabaseCommand(
    Guid CompanyId,
    Guid UserId,
    Guid MasterDatabaseId,
    string Name,
    string NewUser,
    string NewPassword
) : IRequest<Guid>, IQuotaMutationCommand;

public class CreateManagedDatabaseCommandHandler : IRequestHandler<CreateManagedDatabaseCommand, Guid>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IControlPlaneOrchestrator _orchestrator;
    private readonly IEncryptionService? _encryptionService;

    public CreateManagedDatabaseCommandHandler(IApplicationDbContext context, IAuthorizationService authorizationService, IControlPlaneOrchestrator orchestrator, IEncryptionService? encryptionService = null)
    {
        _context = context;
        _authorizationService = authorizationService;
        _orchestrator = orchestrator;
        _encryptionService = encryptionService;
    }

    public async Task<Guid> Handle(CreateManagedDatabaseCommand request, CancellationToken cancellationToken)
    {
        if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
        {
            throw new ForbiddenException();
        }

        if (_encryptionService is null)
            throw new InvalidOperationException("Encryption service is required to store database credentials.");

        var masterDb = await _context.DatabaseInstances
            .FirstOrDefaultAsync(d => d.Id == request.MasterDatabaseId && d.CompanyId == request.CompanyId, cancellationToken);

        if (masterDb == null)
        {
            throw new NotFoundException("Master database not found");
        }

        var masterConnectionSecret = await _context.Secrets
            .FirstOrDefaultAsync(s => s.Id == masterDb.ConnectionSecretId, cancellationToken);
        if (masterConnectionSecret != null)
        {
            masterDb.ConnectionSecret = masterConnectionSecret;
        }

        var result = await _orchestrator.CreateManagedDatabaseAsync(masterDb, request.Name, request.NewUser, request.NewPassword, cancellationToken);

        if (!result.Success)
        {
            throw new BusinessException($"Failed to create managed database: {result.Error}");
        }

        var connectionSecret = new Secret
        {
            CompanyId = request.CompanyId,
            Name = $"database-{request.Name}-connection-string",
            EncryptedValue = _encryptionService.Encrypt($"postgresql://{Uri.EscapeDataString(request.NewUser)}:{Uri.EscapeDataString(request.NewPassword)}@{masterDb.Host}:{masterDb.Port}/{Uri.EscapeDataString(request.Name)}"),
            Provider = SecretProvider.Local
        };

        _context.Secrets.Add(connectionSecret);

        var managedDb = DatabaseInstance.Create(
            request.CompanyId,
            masterDb.ProjectId,
            request.Name,
            DatabaseProvider.External,
            masterDb.ServerId,
            masterDb.StorageConfigId,
            connectionSecret.Id,
            masterDb.Engine,
            masterDb.Host,
            masterDb.Port,
            request.Name
        );
        managedDb.ConnectionSecret = connectionSecret;

        _context.DatabaseInstances.Add(managedDb);

        var company = await _context.Companies.FirstOrDefaultAsync(c => c.Id == request.CompanyId, cancellationToken);
        if (company != null)
        {
            var defaultPolicy = DunckOps.Application.Factories.DefaultBackupPolicyFactory.CreateForDatabase(company, managedDb);
            _context.BackupPolicys.Add(defaultPolicy);
        }

        await _context.SaveChangesAsync(cancellationToken);

        return managedDb.Id;
    }
}
