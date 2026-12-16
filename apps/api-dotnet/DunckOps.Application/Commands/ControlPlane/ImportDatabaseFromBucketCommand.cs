using System;
using System.Linq;
using System.Text.Json;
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

public record ImportDatabaseFromBucketCommand(
    Guid CompanyId,
    Guid UserId,
    Guid ProjectId,
    Guid StorageConfigId,
    string BucketName,
    Guid? ServerId,
    string DatabaseInstanceName,
    string DatabaseName,
    string Provider, // "docker" ou outro
    string DbUsername,
    string DbPassword,
    int Port = 5432,
    string Host = "localhost",
    string? PostgresVersion = null,
    string? BackupPrefix = null,
    string? RequestHost = null
) : IRequest<Guid>; // Retorna o ID do RestoreJob criado

public class ImportDatabaseFromBucketCommandHandler : IRequestHandler<ImportDatabaseFromBucketCommand, Guid>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IEncryptionService _encryptionService;
    private readonly IBackgroundJobService _backgroundJobService;
    private readonly Microsoft.Extensions.Configuration.IConfiguration _configuration;

    public ImportDatabaseFromBucketCommandHandler(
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

    public async Task<Guid> Handle(ImportDatabaseFromBucketCommand request, CancellationToken cancellationToken)
    {
        // 1. Validar permissões (admin)
        if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
        {
            throw new ForbiddenException($"Acesso negado. CompanyId: {request.CompanyId}, UserId: {request.UserId}");
        }

        // 2. Buscar o storage config original
        var originalStorage = await _context.StorageConfigs
            .FirstOrDefaultAsync(sc => sc.Id == request.StorageConfigId && sc.CompanyId == request.CompanyId, cancellationToken);

        if (originalStorage == null)
        {
            throw new NotFoundException("Configuração de storage original não encontrada.", "storage_config.not_found");
        }

        // 3. Validar se o bucket já tem um banco de dados no projeto
        var bucketAlreadyInUse = await _context.DatabaseInstances
            .Include(db => db.StorageConfig)
            .AnyAsync(db =>
                db.ProjectId == request.ProjectId &&
                !db.IsTemporary &&
                db.StorageConfig != null &&
                db.StorageConfig.Bucket == request.BucketName, cancellationToken);

        if (bucketAlreadyInUse)
        {
            throw new BusinessException(LocalizedText.Select("Este bucket já está vinculado a um banco de dados ativo neste projeto.", "This bucket is already linked to an active database in this project."));
        }

        // 5. Criar o Secret de conexão
        var escapedUser = Uri.EscapeDataString(request.DbUsername);
        var escapedPass = Uri.EscapeDataString(request.DbPassword);
        var escapedDatabase = Uri.EscapeDataString(request.DatabaseName);
        var connectionString = $"postgresql://{escapedUser}:{escapedPass}@{request.Host}:{request.Port}/{escapedDatabase}";
        var connectionSecret = new Secret
        {
            CompanyId = request.CompanyId,
            Name = $"database-{request.DatabaseInstanceName}-connection-string",
            EncryptedValue = _encryptionService.Encrypt(connectionString),
            Provider = SecretProvider.Local
        };

        _context.Secrets.Add(connectionSecret);
        await _context.SaveChangesAsync(cancellationToken);

        DatabaseInstance database;
        bool isDocker = string.Equals(request.Provider, "docker", StringComparison.OrdinalIgnoreCase);
        var normalizedBackupPrefix = request.BackupPrefix?.Trim().Trim('/');

        if (isDocker && string.IsNullOrWhiteSpace(request.BackupPrefix))
        {
            throw new BusinessException(LocalizedText.Select("Selecione a pasta do backup no bucket antes de importar o banco.", "Select the backup folder in the bucket before importing the database."));
        }

        if (isDocker)
        {
            var dockerAgentUrl = _configuration["DOCKER_AGENT_URL"] ?? "http://localhost:8080";
            var dockerHost = string.IsNullOrWhiteSpace(_configuration["DOCKER_AGENT_EXTERNAL_HOST"]) ? (request.RequestHost ?? new Uri(dockerAgentUrl).Host) : _configuration["DOCKER_AGENT_EXTERNAL_HOST"];

            // Para Docker, criamos uma instância temporária que serve como âncora de origem do clone.
            // O worker do DockerAgent usará o StorageConfig dela (que aponta para o bucket selecionado)
            // para baixar o backup do S3 e subir o container oficial.
            // A instância definitiva com a porta host correta e provider DockerClone será criada no final pelo restore job.
            database = DatabaseInstance.Create(
                companyId: request.CompanyId,
                projectId: request.ProjectId,
                name: $"temp-import-{Guid.NewGuid().ToString()[..8]}",
                provider: DatabaseProvider.Docker,
                serverId: request.ServerId,
                storageConfigId: originalStorage.Id,
                connectionSecretId: connectionSecret.Id,
                engine: DatabaseEngine.Postgresql,
                host: dockerHost ?? "localhost",
                port: request.Port,
                databaseName: request.DatabaseName
            );
            database.ConnectionSecret = connectionSecret;
            database.StorageConfig = originalStorage;

            // Marcamos como temporária para não poluir a listagem principal do usuário até que o clone seja concluído.
            // O campo IsTemporary impede que ela apareça nos painéis.
            typeof(DatabaseInstance).GetProperty("IsTemporary")?.SetValue(database, true);

            if (!string.IsNullOrEmpty(request.PostgresVersion))
            {
                database.UpdateVersion(request.PostgresVersion);
            }
        }
        else
        {
            // Para bases tradicionais/bare-metal, a própria base de dados definitiva é criada diretamente.
            database = DatabaseInstance.Create(
                companyId: request.CompanyId,
                projectId: request.ProjectId,
                name: request.DatabaseInstanceName,
                provider: DatabaseProvider.External,
                serverId: request.ServerId,
                storageConfigId: originalStorage.Id,
                connectionSecretId: connectionSecret.Id,
                engine: DatabaseEngine.Postgresql,
                host: request.Host,
                port: request.Port,
                databaseName: request.DatabaseName
            );
            database.ConnectionSecret = connectionSecret;
            database.StorageConfig = originalStorage;

            if (!string.IsNullOrEmpty(request.PostgresVersion))
            {
                database.UpdateVersion(request.PostgresVersion);
            }
        }

        _context.DatabaseInstances.Add(database);
        await _context.SaveChangesAsync(cancellationToken);

        // 6. Criar e enfileirar o RestoreJob
        var restoreJob = new RestoreJob
        {
            CompanyId = request.CompanyId,
            SourceDatabaseId = database.Id,
            RestorePoint = DateTime.UtcNow,
            Status = JobStatus.Pending,
            IsValidation = false,
            IsClone = isDocker, // Docker necessita de clonagem/criação de container
            TargetName = request.DatabaseInstanceName,
            TargetDataDirectory = isDocker ? DunckOps.Application.Commands.Restores.CreateRestoreJobCommandHandler.LatestBackupTargetMarker : null, // Marcador de latest para o agent
            SourceDataDirectory = isDocker
                ? JsonSerializer.Serialize(new DunckOps.Application.Commands.Restores.BranchRestoreOptions(request.DatabaseInstanceName, request.DbUsername, request.DbPassword, "backup", normalizedBackupPrefix))
                : null,
            UserId = request.UserId,
            RequestedBy = request.UserId.ToString()
        };

        _context.RestoreJobs.Add(restoreJob);
        await _context.SaveChangesAsync(cancellationToken);

        // Enfileirar no Hangfire
        _backgroundJobService.EnqueueRestoreJob(restoreJob.Id.ToString());

        return restoreJob.Id;
    }
}
