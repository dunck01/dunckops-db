using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Application.Commands.ControlPlane;

public record UseLocalDemoEnvironmentCommand(Guid CompanyId, Guid UserId) : IRequest<UseLocalDemoEnvironmentResult>;

public sealed record UseLocalDemoEnvironmentResult(
    Guid ProjectId,
    Guid StorageConfigId,
    Guid DatabaseInstanceId,
    bool CreatedProject,
    bool CreatedStorage,
    bool CreatedDatabase,
    LocalEnvironmentStatusDto Environment
);

public sealed class UseLocalDemoEnvironmentCommandHandler : IRequestHandler<UseLocalDemoEnvironmentCommand, UseLocalDemoEnvironmentResult>
{
    private const string ProjectSlug = "local-demo";
    private const string StorageName = "MinIO local";
    private const string DatabaseName = "dunckops-postgres-demo";

    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly ILocalEnvironmentProbe _probe;
    private readonly IConfiguration _configuration;
    private readonly IEncryptionService _encryptionService;

    public UseLocalDemoEnvironmentCommandHandler(
        IApplicationDbContext context,
        IAuthorizationService authorizationService,
        ILocalEnvironmentProbe _probe,
        IConfiguration configuration,
        IEncryptionService encryptionService)
    {
        _context = context;
        _authorizationService = authorizationService;
        this._probe = _probe;
        _configuration = configuration;
        _encryptionService = encryptionService;
    }

    public async Task<UseLocalDemoEnvironmentResult> Handle(UseLocalDemoEnvironmentCommand request, CancellationToken cancellationToken)
    {
        if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
        {
            throw new ForbiddenException("Apenas administradores podem preparar o ambiente demo local.");
        }

        var environment = await _probe.GetStatusAsync(cancellationToken);
        if (!environment.Enabled)
        {
            throw new ServiceUnavailableException(LocalizedText.Select("Ambiente local Docker não está habilitado nesta API.", "The local Docker environment is not enabled in this API."), "local_environment.disabled");
        }

        if (!environment.Ready)
        {
            throw new ServiceUnavailableException(
                "Ambiente local incompleto. Verifique Docker Agent, runtime gerenciado, MinIO e PostgreSQL demo antes de usar o demo local.",
                "local_environment.not_ready");
        }

        var createdProject = false;
        var project = await _context.Projects
            .FirstOrDefaultAsync(p => p.CompanyId == request.CompanyId && p.Slug == ProjectSlug, cancellationToken);

        if (project is null)
        {
            project = new Project
            {
                CompanyId = request.CompanyId,
                Name = "Ambiente demo local",
                Slug = ProjectSlug
            };
            _context.Projects.Add(project);
            createdProject = true;
        }

        var createdStorage = false;
        var storage = await _context.StorageConfigs
            .Include(s => s.AccessKeySecret)
            .Include(s => s.SecretKeySecret)
            .FirstOrDefaultAsync(s => s.CompanyId == request.CompanyId && s.ProjectId == project.Id && s.Name == StorageName, cancellationToken);

        if (storage is null)
        {
            var accessKeySecret = new Secret
            {
                CompanyId = request.CompanyId,
                Name = "storage-minio-local-access-key",
                EncryptedValue = _encryptionService.Encrypt(_configuration["LOCAL_MINIO_ACCESS_KEY"] ?? "minioadmin"),
                Provider = SecretProvider.Local
            };
            var secretKeySecret = new Secret
            {
                CompanyId = request.CompanyId,
                Name = "storage-minio-local-secret-key",
                EncryptedValue = _encryptionService.Encrypt(_configuration["LOCAL_MINIO_SECRET_KEY"] ?? "minioadmin123"),
                Provider = SecretProvider.Local
            };

            storage = new StorageConfig
            {
                CompanyId = request.CompanyId,
                Project = project,
                ProjectId = project.Id,
                Name = StorageName,
                Provider = StorageProvider.Minio,
                Endpoint = _configuration["LOCAL_MINIO_ENDPOINT"] ?? "http://minio:9000",
                Bucket = _configuration["LOCAL_MINIO_BUCKET"] ?? "pitr-local",
                Region = "us-east-1",
                Prefix = "demo",
                AccessKeySecret = accessKeySecret,
                SecretKeySecret = secretKeySecret,
                Status = HealthStatus.Healthy,
                LastTestedAt = DateTime.UtcNow
            };

            _context.Secrets.Add(accessKeySecret);
            _context.Secrets.Add(secretKeySecret);
            _context.StorageConfigs.Add(storage);
            createdStorage = true;
        }

        var createdDatabase = false;
        var database = await _context.DatabaseInstances
            .FirstOrDefaultAsync(d => d.CompanyId == request.CompanyId && d.Name == DatabaseName, cancellationToken);

        if (database is null)
        {
            var host = _configuration["LOCAL_POSTGRES_DEMO_HOST"] ?? "postgres-demo";
            var port = int.TryParse(_configuration["LOCAL_POSTGRES_DEMO_PORT"], out var parsedPort) ? parsedPort : 5432;
            var dbName = _configuration["LOCAL_POSTGRES_DEMO_DATABASE"] ?? "demo";
            var user = _configuration["LOCAL_POSTGRES_DEMO_USER"] ?? "postgres";
            var password = _configuration["LOCAL_POSTGRES_DEMO_PASSWORD"] ?? "postgres";
            var connectionString = $"Host={host};Port={port};Database={dbName};Username={user};Password={password}";

            var connectionSecret = new Secret
            {
                CompanyId = request.CompanyId,
                Name = "database-postgres-demo-local-connection-string",
                EncryptedValue = _encryptionService.Encrypt(connectionString),
                Provider = SecretProvider.Local
            };

            database = DatabaseInstance.Create(
                request.CompanyId,
                project.Id,
                DatabaseName,
                DatabaseProvider.Docker,
                serverId: null,
                storageConfigId: storage.Id,
                connectionSecretId: connectionSecret.Id,
                engine: DatabaseEngine.Postgresql,
                host: host,
                port: port,
                databaseName: dbName);
            database.ConnectionSecret = connectionSecret;
            database.StorageConfig = storage;

            _context.Secrets.Add(connectionSecret);
            _context.DatabaseInstances.Add(database);
            createdDatabase = true;
        }

        await _context.SaveChangesAsync(cancellationToken);

        return new UseLocalDemoEnvironmentResult(
            project.Id,
            storage.Id,
            database.Id,
            createdProject,
            createdStorage,
            createdDatabase,
            environment);
    }
}
