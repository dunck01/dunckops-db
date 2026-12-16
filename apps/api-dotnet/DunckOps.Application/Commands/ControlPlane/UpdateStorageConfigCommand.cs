using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Application.Commands.ControlPlane;

public record UpdateStorageConfigCommand(
    Guid CompanyId,
    Guid UserId,
    Guid StorageConfigId,
    string Name,
    string Provider,
    string Endpoint,
    string Bucket,
    string? Region,
    string? Prefix,
    string AccessKeyId,
    string SecretAccessKey,
    Guid? ReplicationStorageConfigId = null,
    string? HostKeyFingerprint = null
) : IRequest<bool>;

public class UpdateStorageConfigCommandHandler : IRequestHandler<UpdateStorageConfigCommand, bool>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IControlPlaneOrchestrator _orchestrator;
    private readonly IEncryptionService _encryptionService;

    public UpdateStorageConfigCommandHandler(
        IApplicationDbContext context,
        IAuthorizationService authorizationService,
        IControlPlaneOrchestrator orchestrator,
        IEncryptionService encryptionService)
    {
        _context = context;
        _authorizationService = authorizationService;
        _orchestrator = orchestrator;
        _encryptionService = encryptionService;
    }

    public async Task<bool> Handle(UpdateStorageConfigCommand request, CancellationToken cancellationToken)
    {
        if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
        {
            throw new ForbiddenException();
        }

        var storageConfig = await _context.StorageConfigs
            .Include(sc => sc.AccessKeySecret)
            .Include(sc => sc.SecretKeySecret)
            .FirstOrDefaultAsync(sc => sc.Id == request.StorageConfigId && sc.CompanyId == request.CompanyId, cancellationToken);

        if (storageConfig == null)
        {
            return false;
        }

        var provider = StorageConfigRules.Parse(request.Provider) ?? StorageProvider.CustomS3;

        if (request.ReplicationStorageConfigId.HasValue && request.ReplicationStorageConfigId.Value == storageConfig.Id)
        {
            throw new BusinessException(LocalizedText.Select("Não é possível definir o próprio storage como destino de replicação.", "You cannot set the storage itself as the replication target."));
        }

        // Atualiza campos básicos do StorageConfig
        storageConfig.Name = request.Name;
        storageConfig.Provider = provider;
        storageConfig.Endpoint = provider == StorageProvider.Local ? "" : request.Endpoint ?? "";
        storageConfig.Bucket = provider == StorageProvider.Local ? "local" : request.Bucket;
        storageConfig.HostKeyFingerprint = provider == StorageProvider.Sftp ? request.HostKeyFingerprint : null;
        storageConfig.Region = request.Region;
        storageConfig.Prefix = request.Prefix;
        storageConfig.ReplicationStorageConfigId = request.ReplicationStorageConfigId;
        storageConfig.Status = HealthStatus.Unknown;
        storageConfig.LastTestedAt = null;
        storageConfig.MarkAsUpdated();

        // Atualiza os segredos associados se fornecidos (não vazios)
        if (!string.IsNullOrWhiteSpace(request.AccessKeyId) && storageConfig.AccessKeySecret != null)
        {
            storageConfig.AccessKeySecret.EncryptedValue = _encryptionService.Encrypt(request.AccessKeyId);
            storageConfig.AccessKeySecret.Name = $"storage-{request.Name}-access-key";
            storageConfig.AccessKeySecret.MarkAsUpdated();
            _context.Secrets.Update(storageConfig.AccessKeySecret);
        }

        if (!string.IsNullOrWhiteSpace(request.SecretAccessKey) && storageConfig.SecretKeySecret != null)
        {
            storageConfig.SecretKeySecret.EncryptedValue = _encryptionService.Encrypt(request.SecretAccessKey);
            storageConfig.SecretKeySecret.Name = $"storage-{request.Name}-secret-key";
            storageConfig.SecretKeySecret.MarkAsUpdated();
            _context.Secrets.Update(storageConfig.SecretKeySecret);
        }

        _context.StorageConfigs.Update(storageConfig);
        await _context.SaveChangesAsync(cancellationToken);

        // Buscar todos os bancos vinculados a esse Storage
        var databases = await _context.DatabaseInstances
            .Include(d => d.StorageConfig)
                .ThenInclude(sc => sc!.AccessKeySecret)
            .Include(d => d.StorageConfig)
                .ThenInclude(sc => sc!.SecretKeySecret)
            .Include(d => d.BackupEncryptionSecret)
            .Include(d => d.ConnectionSecret)
            .Where(d => d.StorageConfigId == storageConfig.Id && d.CompanyId == request.CompanyId)
            .ToListAsync(cancellationToken);

        // Sincronizar as novas chaves diretamente com os bancos físicos
        foreach (var db in databases)
        {
            var policy = await _context.BackupPolicys
                .FirstOrDefaultAsync(p => p.DatabaseInstanceId == db.Id && p.PitrEnabled, cancellationToken);

            if (policy != null)
            {
                var result = await _orchestrator.ApplyBackupPolicySettingsAsync(db, policy, cancellationToken);
                if (!result.Success)
                {
                    throw new InvalidOperationException($"Failed to reapply backup policy settings after storage config update for database '{db.Name}': {result.Error}");
                }

                if (result.Status == "needs_restart")
                {
                    var restartResult = await _orchestrator.RestartDatabaseContainerAsync(db, cancellationToken);
                    if (!restartResult.Success)
                    {
                        throw new InvalidOperationException($"Failed to restart database container after storage config update for database '{db.Name}': {restartResult.Error}");
                    }
                }

                var verificationResult = await _orchestrator.VerifyPitrWalArchiveAsync(db, cancellationToken);
                if (!verificationResult.Success)
                {
                    throw new InvalidOperationException($"Failed to verify PITR WAL archive after storage config update for database '{db.Name}': {verificationResult.Error}");
                }
            }
        }

        return true;
    }
}
