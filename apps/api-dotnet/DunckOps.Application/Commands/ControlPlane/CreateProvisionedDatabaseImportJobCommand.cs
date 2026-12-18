using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Commands.Restores;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

public record CreateProvisionedDatabaseImportJobCommand(
    Guid CompanyId,
    Guid UserId,
    Guid ProjectId,
    string Name,
    Guid? ServerId,
    Guid? StorageConfigId,
    string? ConnectionString,
    bool? EnableBackupEncryption = null,
    string? PostgresVersion = null,
    string? DbUsername = null,
    string? DbPassword = null,
    string? RequestHost = null,
    string? Engine = null
) : IRequest<Guid>, IQuotaMutationCommand;

public class CreateProvisionedDatabaseImportJobCommandHandler : IRequestHandler<CreateProvisionedDatabaseImportJobCommand, Guid>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IEncryptionService _encryptionService;
    private readonly IBackgroundJobService _backgroundJobService;
    private readonly Microsoft.Extensions.Configuration.IConfiguration _configuration;

    public CreateProvisionedDatabaseImportJobCommandHandler(
        IApplicationDbContext context,
        IAuthorizationService authorizationService,
        IEncryptionService encryptionService,
        IBackgroundJobService backgroundJobService,
        Microsoft.Extensions.Configuration.IConfiguration configuration)
    {
        _context = context;
        _authorizationService = authorizationService;
        _encryptionService = encryptionService;
        _backgroundJobService = backgroundJobService;
        _configuration = configuration;
    }

    public async Task<Guid> Handle(CreateProvisionedDatabaseImportJobCommand request, CancellationToken cancellationToken)
    {
        if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
        {
            throw new ForbiddenException();
        }

        var company = await _context.Companies.FirstOrDefaultAsync(c => c.Id == request.CompanyId, cancellationToken);
        DatabaseEngineSupport.EnsurePostgres(DatabaseEngineSupport.Resolve(request.Engine, request.ConnectionString));
        if (company is null || !company.IsActive || !await _context.Projects.AsNoTracking().AnyAsync(
            p => p.Id == request.ProjectId && p.CompanyId == request.CompanyId && p.IsActive, cancellationToken))
            throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Projeto ativo da empresa não encontrado.", "Active company project not found."));
        if (request.ServerId.HasValue && !await _context.Servers.AsNoTracking().AnyAsync(
            s => s.Id == request.ServerId && s.CompanyId == request.CompanyId && s.IsActive, cancellationToken))
            throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Servidor não pertence à empresa.", "Server does not belong to the company."));
        if (request.StorageConfigId.HasValue && !await _context.StorageConfigs.AsNoTracking().AnyAsync(
            s => s.Id == request.StorageConfigId && s.CompanyId == request.CompanyId
                && s.ProjectId == request.ProjectId && s.IsActive, cancellationToken))
            throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Storage ativo não pertence ao projeto da empresa.", "Active storage does not belong to the company project."));

        var username = string.IsNullOrWhiteSpace(request.DbUsername) ? "postgres" : request.DbUsername.Trim();
        var password = string.IsNullOrWhiteSpace(request.DbPassword)
            ? Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))
            : request.DbPassword;
        var databaseName = request.Name.Trim();
        var temporaryName = $"temp-provision-{Guid.NewGuid().ToString()[..8]}";

        var storageConfigId = await ResolveStorageConfigIdAsync(
            request.CompanyId,
            request.ProjectId,
            request.StorageConfigId,
            databaseName,
            cancellationToken);

        var isCleanProvision = string.IsNullOrWhiteSpace(request.ConnectionString);
        var sourceConnectionSecret = new Secret
        {
            CompanyId = request.CompanyId,
            Name = $"database-{temporaryName}-source-connection-string",
            EncryptedValue = _encryptionService.Encrypt(isCleanProvision
                ? $"postgresql://{Uri.EscapeDataString(username)}:{Uri.EscapeDataString(password)}@localhost:5432/{Uri.EscapeDataString(databaseName)}"
                : request.ConnectionString!),
            Provider = SecretProvider.Local
        };

        _context.Secrets.Add(sourceConnectionSecret);

        var targetCredentialsSecret = new Secret
        {
            CompanyId = request.CompanyId,
            Name = $"database-{temporaryName}-target-credentials",
            EncryptedValue = _encryptionService.Encrypt(JsonSerializer.Serialize(new { username, password })),
            Provider = SecretProvider.Local
        };
        _context.Secrets.Add(targetCredentialsSecret);

        Secret? encryptionSecret = null;
        if (request.EnableBackupEncryption == true)
        {
            byte[] keyBytes = new byte[32];
            using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create())
            {
                rng.GetBytes(keyBytes);
            }

            encryptionSecret = new Secret
            {
                CompanyId = request.CompanyId,
                Name = $"database-{request.Name}-backup-encryption-key",
                EncryptedValue = _encryptionService.Encrypt(Convert.ToBase64String(keyBytes)),
                Provider = SecretProvider.Local
            };

            _context.Secrets.Add(encryptionSecret);
        }

        var dockerAgentUrl = _configuration["DOCKER_AGENT_URL"] ?? "http://localhost:8080";
        var dockerHost = string.IsNullOrWhiteSpace(_configuration["DOCKER_AGENT_EXTERNAL_HOST"])
            ? (request.RequestHost ?? new Uri(dockerAgentUrl).Host)
            : _configuration["DOCKER_AGENT_EXTERNAL_HOST"];

        var temporaryDatabase = DatabaseInstance.Create(
            companyId: request.CompanyId,
            projectId: request.ProjectId,
            name: temporaryName,
            provider: DatabaseProvider.Docker,
            serverId: request.ServerId,
            storageConfigId: storageConfigId,
            connectionSecretId: sourceConnectionSecret.Id,
            engine: DatabaseEngine.Postgresql,
            host: dockerHost ?? "localhost",
            port: 5432,
            databaseName: databaseName);
        temporaryDatabase.ConnectionSecret = sourceConnectionSecret;
        if (!string.IsNullOrWhiteSpace(request.PostgresVersion))
        {
            temporaryDatabase.UpdateVersion(request.PostgresVersion.Trim());
        }

        if (encryptionSecret != null)
        {
            temporaryDatabase.SetBackupEncryptionSecret(encryptionSecret.Id);
            temporaryDatabase.BackupEncryptionSecret = encryptionSecret;
        }

        typeof(DatabaseInstance).GetProperty(nameof(DatabaseInstance.IsTemporary))?.SetValue(temporaryDatabase, true);

        _context.DatabaseInstances.Add(temporaryDatabase);
        await _context.SaveChangesAsync(cancellationToken);

        var restoreJob = new RestoreJob
        {
            CompanyId = request.CompanyId,
            SourceDatabaseId = temporaryDatabase.Id,
            RestorePoint = DateTime.UtcNow,
            Status = JobStatus.Pending,
            IsValidation = false,
            IsClone = false,
            TargetName = request.Name,
            SourceDataDirectory = JsonSerializer.Serialize(new BranchRestoreOptions(
                databaseName,
                null,
                null,
                isCleanProvision ? "provision_clean" : "connection_import",
                CredentialSecretId: targetCredentialsSecret.Id)),
            UserId = request.UserId,
            RequestedBy = request.UserId.ToString()
        };

        _context.RestoreJobs.Add(restoreJob);
        await _context.SaveChangesAsync(cancellationToken);

        _backgroundJobService.EnqueueRestoreJob(restoreJob.Id.ToString());
        return restoreJob.Id;
    }

    private async Task<Guid?> ResolveStorageConfigIdAsync(
        Guid companyId,
        Guid projectId,
        Guid? requestedStorageConfigId,
        string databaseName,
        CancellationToken cancellationToken)
    {
        if (requestedStorageConfigId.HasValue)
        {
            return requestedStorageConfigId;
        }

        var existingStorageId = await _context.StorageConfigs
            .Where(s => s.CompanyId == companyId && s.ProjectId == projectId)
            // The form's default option is the project's automatic storage (bundled MinIO or local disk): honour it first.
            .OrderByDescending(s => (s.Provider == StorageProvider.Minio && s.Name == StorageFallbackHelper.BundledMinioName)
                || (s.Provider == StorageProvider.Local && s.Name == StorageFallbackHelper.DefaultLocalDiskName))
            .ThenByDescending(s => s.LastTestedAt.HasValue)
            .ThenByDescending(s => s.LastTestedAt)
            .ThenByDescending(s => s.CreatedAt)
            .Select(s => (Guid?)s.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (existingStorageId.HasValue || !StorageFallbackHelper.IsLocalEnvironmentEnabled(_configuration))
        {
            return existingStorageId;
        }

        var fallbackStorage = StorageFallbackHelper.GetDefaultStorage(
            companyId,
            projectId,
            databaseName,
            _configuration,
            _encryptionService);

        _context.Secrets.Add(fallbackStorage.AccessKeySecret);
        _context.Secrets.Add(fallbackStorage.SecretKeySecret);
        _context.StorageConfigs.Add(fallbackStorage);
        await _context.SaveChangesAsync(cancellationToken);

        return fallbackStorage.Id;
    }
}
