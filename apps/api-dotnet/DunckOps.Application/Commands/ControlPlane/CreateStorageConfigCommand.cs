using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using MediatR;

namespace DunckOps.Application.Commands.ControlPlane;

public record CreateStorageConfigCommand(
    Guid CompanyId,
    Guid UserId,
    Guid ProjectId,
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
) : IRequest<Guid>;

public class CreateStorageConfigCommandHandler : IRequestHandler<CreateStorageConfigCommand, Guid>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IEncryptionService _encryptionService;

    public CreateStorageConfigCommandHandler(IApplicationDbContext context, IAuthorizationService authorizationService, IEncryptionService encryptionService)
    {
        _context = context;
        _authorizationService = authorizationService;
        _encryptionService = encryptionService;
    }

    public async Task<Guid> Handle(CreateStorageConfigCommand request, CancellationToken cancellationToken)
    {
        if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
        {
            throw new ForbiddenException();
        }

        var accessKeySecret = new Secret
        {
            CompanyId = request.CompanyId,
            Name = $"storage-{request.Name}-access-key",
            EncryptedValue = _encryptionService.Encrypt(request.AccessKeyId ?? ""),
            Provider = SecretProvider.Local
        };

        var secretKeySecret = new Secret
        {
            CompanyId = request.CompanyId,
            Name = $"storage-{request.Name}-secret-key",
            EncryptedValue = _encryptionService.Encrypt(request.SecretAccessKey ?? ""),
            Provider = SecretProvider.Local
        };

        _context.Secrets.Add(accessKeySecret);
        _context.Secrets.Add(secretKeySecret);
        await _context.SaveChangesAsync(cancellationToken);

        var provider = StorageConfigRules.Parse(request.Provider) ?? StorageProvider.CustomS3;

        var storageConfig = new StorageConfig
        {
            CompanyId = request.CompanyId,
            ProjectId = request.ProjectId,
            Name = request.Name,
            Provider = provider,
            Endpoint = provider == StorageProvider.Local ? "" : request.Endpoint ?? "",
            Bucket = provider == StorageProvider.Local ? "local" : request.Bucket,
            Region = request.Region,
            Prefix = request.Prefix,
            AccessKeySecretId = accessKeySecret.Id,
            SecretKeySecretId = secretKeySecret.Id,
            Status = HealthStatus.Unknown,
            LastTestedAt = null,
            ReplicationStorageConfigId = request.ReplicationStorageConfigId,
            HostKeyFingerprint = provider == StorageProvider.Sftp ? request.HostKeyFingerprint : null
        };

        _context.StorageConfigs.Add(storageConfig);
        await _context.SaveChangesAsync(cancellationToken);

        return storageConfig.Id;
    }
}
