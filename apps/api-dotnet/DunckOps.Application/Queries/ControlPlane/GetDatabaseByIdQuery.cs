using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Interfaces.Adapters;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using DunckOps.Application.DTOs;
using DunckOps.Application.Common.Security;

namespace DunckOps.Application.Queries.ControlPlane;

public record GetDatabaseByIdQuery(Guid CompanyId, Guid UserId, Guid DatabaseId) : IRequest<DatabaseDetailResultDto?>;

public record DatabaseDetailResultDto(
    DatabaseInstanceDto Database,
    BackupSummaryDto? LatestBackup,
    BackupPolicySummaryDto? BackupPolicy
);

public record BackupSummaryDto(
    Guid Id,
    string Status,
    string Type,
    System.DateTime CreatedAt
);

public record BackupPolicySummaryDto(
    Guid Id,
    string Frequency,
    string RetentionDays,
    System.DateTime CreatedAt
);

public class GetDatabaseByIdQueryHandler : IRequestHandler<GetDatabaseByIdQuery, DatabaseDetailResultDto?>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IEngineAdapterRegistry _engineAdapterRegistry;
    private readonly IEncryptionService _encryptionService;
    private readonly IDockerAgentRunner _dockerAgentRunner;
    private readonly IEngineInitialProtectionJobs _initialProtection;

    public GetDatabaseByIdQueryHandler(
        IApplicationDbContext context, 
        IAuthorizationService authorizationService, 
        IEngineAdapterRegistry engineAdapterRegistry,
        IEncryptionService encryptionService,
        IDockerAgentRunner dockerAgentRunner,
        IEngineInitialProtectionJobs initialProtection)
    {
        _context = context;
        _authorizationService = authorizationService;
        _engineAdapterRegistry = engineAdapterRegistry;
        _encryptionService = encryptionService;
        _dockerAgentRunner = dockerAgentRunner;
        _initialProtection = initialProtection;
    }

    public async Task<DatabaseDetailResultDto?> Handle(GetDatabaseByIdQuery request, CancellationToken cancellationToken)
    {
        var database = await _authorizationService.AssertDatabasePermissionAsync(request.CompanyId, request.UserId, request.DatabaseId, "view", cancellationToken);

        if (database == null) return null;

        var capabilities = await _engineAdapterRegistry.GetAdapter(database.Engine).DetectCapabilitiesAsync(database, cancellationToken);
        var protection = database.Engine is DatabaseEngine.Mysql or DatabaseEngine.Mariadb or DatabaseEngine.Mongodb or DatabaseEngine.Cassandra
            ? await _initialProtection.DescribeAsync(request.CompanyId, database.Id, cancellationToken)
            : null;
        // Never return customer credentials in API payloads; frontend uses engine-native placeholders.
        var clusterHost = await DunckOps.Application.Common.Helpers.ManagedClusterDatabase.FindHostAsync(_context, database, cancellationToken);
        string? connectionString = null;

        var dbDto = new DatabaseInstanceDto(
            database.Id,
            database.ProjectId,
            database.ServerId,
            database.Name,
            database.Engine.ToString().ToLower(),
            database.Version,
            database.Host,
            database.Port,
            database.DatabaseName,
            database.Status.ToString().ToLower(),
            database.Provider.ToString().ToLower(),
            database.StorageConfigId,
            database.IsClone,
            database.IsTemporary,
            database.ClonedFromId,
            database.LineageRootId,
            database.IsDefaultBranch,
            database.IsProtectedBranch,
            database.BranchRole.ToString().ToLower(),
            database.ComputeProfile.ToString().ToLower(),
            database.PromotedFromId,
            database.PromotedAt,
            database.CreatedAt,
            database.UpdatedAt,
            database.Project != null ? new ProjectSummaryDto(database.Project.Id, database.Project.Name) : null,
            database.StorageConfig != null ? new StorageConfigSummaryDto(database.StorageConfig.Id, database.StorageConfig.Name, database.StorageConfig.Provider.ToString().ToLower(), database.StorageConfig.Status.ToString().ToLower()) : null,
            capabilities,
            connectionString,
            BackupEncryptionEnabled: database.BackupEncryptionSecretId.HasValue,
            ApplyDelaySeconds: database.ApplyDelaySeconds,
            ReplayPaused: database.ReplayPaused,
            ReplayPausedAt: database.ReplayPausedAt
        )
        {
            ProtectionJobId = protection?.JobId,
            ProtectionPhase = protection?.Phase,
            ProtectionNextAttemptAtUtc = protection?.NextAttemptAtUtc,
            PublishedBindAddress = database.PublishedBindAddress,
            PublishedPort = database.PublishedPort,
            PublicAccessEnabled = database.PublicAccessEnabled,
            PublicPort = database.PublicPort,
            PublicAllowedSources = database.PublicAllowedSources,
            ClusterDatabaseId = clusterHost?.Id,
            ClusterDatabaseName = clusterHost?.Name
        };

        var canViewBackups = await _authorizationService.AssertDatabasePermissionAsync(
            request.CompanyId, request.UserId, database.Id, PermissionNames.BackupView, cancellationToken) != null;
        var latestBackup = canViewBackups
            ? await _context.Backups
                .AsNoTracking()
                .Where(b => b.DatabaseInstanceId == database.Id && b.CompanyId == request.CompanyId)
                .OrderByDescending(b => b.CreatedAt)
                .FirstOrDefaultAsync(cancellationToken)
            : null;

        BackupSummaryDto? backupDto = null;
        if (latestBackup != null)
        {
            backupDto = new BackupSummaryDto(latestBackup.Id, latestBackup.Status.ToString(), latestBackup.Type.ToString(), latestBackup.CreatedAt);
        }

        // NOTE: BackupPolicy isn't scaffolded fully in DbContext, so we'll mock it for now.
        BackupPolicySummaryDto? policyDto = null;

        return new DatabaseDetailResultDto(dbDto, backupDto, policyDto);
    }

    private async Task<string?> ResolveConnectionStringAsync(DatabaseInstance database, string? encryptedConnectionString, CancellationToken cancellationToken)
    {
        var decryptedConnectionString = DecryptConnectionString(encryptedConnectionString);

        if (database.Engine == DunckOps.Domain.Enums.DatabaseEngine.Postgresql &&
            database.Provider is DatabaseProvider.Docker or DatabaseProvider.DockerClone)
        {
            var dockerConnectionString = await TryResolveDockerConnectionStringAsync(database, decryptedConnectionString, cancellationToken);
            if (!string.IsNullOrWhiteSpace(dockerConnectionString))
            {
                return dockerConnectionString;
            }
        }

        if (!string.IsNullOrWhiteSpace(decryptedConnectionString))
        {
            return decryptedConnectionString;
        }

        return database.Engine switch
        {
            _ => null
        };
    }

    private string? DecryptConnectionString(string? encryptedConnectionString)
    {
        if (string.IsNullOrWhiteSpace(encryptedConnectionString))
        {
            return null;
        }

        try
        {
            var decrypted = _encryptionService.Decrypt(encryptedConnectionString);
            return LooksEncrypted(decrypted) ? null : decrypted;
        }
        catch
        {
            return null;
        }
    }

    private async Task<string?> TryResolveDockerConnectionStringAsync(DatabaseInstance database, string? connectionSecret, CancellationToken cancellationToken)
    {
        try
        {
            var env = await _dockerAgentRunner.GetContainerEnvAsync(database.Name, cancellationToken);
            var config = DatabaseConfigDetector.DetectFromEnv(env);

            var isClone = database.Provider is DatabaseProvider.DockerClone;
            var secretParts = ParsePostgresUri(connectionSecret);

            // Env vars can reflect the original bootstrap database/user. The persisted
            // record/secret has the user-facing credentials created by the API flow.
            var databaseName = isClone
                ? FirstNonEmpty(database.DatabaseName, secretParts?.DatabaseName, config.DatabaseName)
                : FirstNonEmpty(secretParts?.DatabaseName, database.DatabaseName, config.DatabaseName);

            var username = FirstNonEmpty(secretParts?.Username, config.Username, "postgres");
            var password = secretParts?.Password ?? config.Password ?? string.Empty;

            if (string.IsNullOrWhiteSpace(databaseName) || string.IsNullOrWhiteSpace(username))
            {
                return null;
            }

            var escapedUser = System.Uri.EscapeDataString(username);
            var escapedPass = System.Uri.EscapeDataString(password);
            var escapedDatabase = System.Uri.EscapeDataString(databaseName);

            return $"postgresql://{escapedUser}:{escapedPass}@{database.Host}:{database.Port}/{escapedDatabase}";
        }
        catch
        {
            return null;
        }
    }

    private static string? FirstNonEmpty(params string?[] values)
    {
        return values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
    }

    private static PostgresUriParts? ParsePostgresUri(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            !System.Uri.TryCreate(value, System.UriKind.Absolute, out var uri) ||
            (uri.Scheme != "postgresql" && uri.Scheme != "postgres"))
        {
            return null;
        }

        var userInfo = uri.UserInfo.Split(':', 2);
        var username = userInfo.Length > 0 ? System.Uri.UnescapeDataString(userInfo[0]) : null;
        var password = userInfo.Length > 1 ? System.Uri.UnescapeDataString(userInfo[1]) : null;
        var databaseName = uri.AbsolutePath.TrimStart('/');

        return new PostgresUriParts(
            string.IsNullOrWhiteSpace(username) ? null : username,
            password,
            string.IsNullOrWhiteSpace(databaseName) ? null : System.Uri.UnescapeDataString(databaseName));
    }

    private sealed record PostgresUriParts(string? Username, string? Password, string? DatabaseName);

    private static bool LooksEncrypted(string? value)
    {
        return !string.IsNullOrWhiteSpace(value) && value.StartsWith("v1:gcm:", System.StringComparison.OrdinalIgnoreCase);
    }
}
