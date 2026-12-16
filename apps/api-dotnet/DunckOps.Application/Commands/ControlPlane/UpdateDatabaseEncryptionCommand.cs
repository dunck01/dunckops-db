using System;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

public record UpdateDatabaseEncryptionCommand(
    Guid CompanyId,
    Guid UserId,
    Guid DatabaseId,
    bool EnableEncryption
) : IRequest<bool>;

public class UpdateDatabaseEncryptionCommandHandler : IRequestHandler<UpdateDatabaseEncryptionCommand, bool>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IEncryptionService _encryptionService;
    private readonly IControlPlaneOrchestrator _orchestrator;

    public UpdateDatabaseEncryptionCommandHandler(
        IApplicationDbContext context,
        IAuthorizationService authorizationService,
        IEncryptionService encryptionService,
        IControlPlaneOrchestrator orchestrator)
    {
        _context = context;
        _authorizationService = authorizationService;
        _encryptionService = encryptionService;
        _orchestrator = orchestrator;
    }

    public async Task<bool> Handle(UpdateDatabaseEncryptionCommand request, CancellationToken cancellationToken)
    {
        if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
        {
            throw new ForbiddenException();
        }

        var database = await _context.DatabaseInstances
            .Include(d => d.StorageConfig)
                .ThenInclude(sc => sc!.AccessKeySecret)
            .Include(d => d.StorageConfig)
                .ThenInclude(sc => sc!.SecretKeySecret)
            .Include(d => d.BackupEncryptionSecret)
            .Include(d => d.ConnectionSecret)
            .FirstOrDefaultAsync(d => d.Id == request.DatabaseId && d.CompanyId == request.CompanyId, cancellationToken);

        if (database == null)
        {
            return false;
        }

        bool hasChanges = false;

        if (request.EnableEncryption)
        {
            if (database.BackupEncryptionSecretId == null)
            {
                // Gerar nova chave simétrica de 256 bits (32 bytes) para Libsodium
                byte[] keyBytes = new byte[32];
                using (var rng = RandomNumberGenerator.Create())
                {
                    rng.GetBytes(keyBytes);
                }
                string base64Key = Convert.ToBase64String(keyBytes);

                var encryptionSecret = new Secret
                {
                    CompanyId = request.CompanyId,
                    Name = $"database-{database.Name}-backup-encryption-key-{DateTime.UtcNow:yyyyMMddHHmmss}",
                    EncryptedValue = _encryptionService.Encrypt(base64Key),
                    Provider = SecretProvider.Local
                };

                _context.Secrets.Add(encryptionSecret);
                await _context.SaveChangesAsync(cancellationToken);

                database.SetBackupEncryptionSecret(encryptionSecret.Id);
                database.BackupEncryptionSecret = encryptionSecret;
                hasChanges = true;
            }
        }
        else if (database.BackupEncryptionSecretId != null)
        {
            // Preserva a chave: backups anteriores continuam restauráveis.
            database.SetBackupEncryptionSecret(null);
            database.BackupEncryptionSecret = null;
            hasChanges = true;
        }

        if (hasChanges)
        {
            _context.DatabaseInstances.Update(database);
            await _context.SaveChangesAsync(cancellationToken);

            // Se o banco tiver políticas de backup com PITR ativo, atualiza as variáveis do archive_command em tempo de execução
            var policy = await _context.BackupPolicys
                .FirstOrDefaultAsync(p => p.DatabaseInstanceId == database.Id && p.CompanyId == request.CompanyId, cancellationToken);

            if (policy != null && policy.PitrEnabled)
            {
                var result = await _orchestrator.ApplyBackupPolicySettingsAsync(database, policy, cancellationToken);
                if (!result.Success)
                {
                    throw new InvalidOperationException($"Failed to reapply backup policy settings after encryption change: {result.Error}");
                }

                if (result.Status == "needs_restart")
                {
                    var restartResult = await _orchestrator.RestartDatabaseContainerAsync(database, cancellationToken);
                    if (!restartResult.Success)
                    {
                        throw new InvalidOperationException($"Failed to restart database container after encryption change: {restartResult.Error}");
                    }
                }

                var verificationResult = await _orchestrator.VerifyPitrWalArchiveAsync(database, cancellationToken);
                if (!verificationResult.Success)
                {
                    throw new InvalidOperationException($"Failed to verify PITR WAL archive after encryption change: {verificationResult.Error}");
                }
            }
        }

        return true;
    }
}
