using System.Linq;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Commands.ControlPlane;
using DunckOps.Application.Queries.ControlPlane;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DunckOps.Api.Endpoints;

public class DatabaseEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1").WithTags("Databases").RequireAuthorization();
        group.MapPost("/databases/{databaseId:guid}/protection/rerun", async (Guid databaseId, RerunProtectionRequest request,
            IMediator mediator, HttpContext context, CancellationToken ct) =>
        {
            var result = await mediator.Send(new RerunCassandraProtectionCommand(EndpointClaims.GetCompanyId(context),
                EndpointClaims.GetUserId(context), databaseId, request.Consent), ct);
            return Results.Accepted($"/api/v1/jobs/{result.JobId}", result);
        }).RequireRateLimiting("sensitive");
        // Recurring native restore proof (MySQL, MariaDB, MongoDB, Cassandra): history, run now, frequency.
        group.MapGet("/databases/{databaseId:guid}/native-verification", async (Guid databaseId, IMediator mediator, HttpContext context, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new DunckOps.Application.Commands.ControlPlane.GetNativeVerificationQuery(
                EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context), databaseId), ct)));
        group.MapPost("/databases/{databaseId:guid}/native-verification", async (Guid databaseId, IMediator mediator, HttpContext context, CancellationToken ct) =>
        {
            var jobId = await mediator.Send(new DunckOps.Application.Commands.ControlPlane.RequestNativeVerificationCommand(
                EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context), databaseId), ct);
            return Results.Accepted($"/api/v1/jobs/{jobId}", new { jobId });
        }).RequireRateLimiting("sensitive");
        group.MapPut("/databases/{databaseId:guid}/native-verification/schedule", async (Guid databaseId, NativeVerificationScheduleRequest request,
            IMediator mediator, HttpContext context, CancellationToken ct) =>
        {
            await mediator.Send(new DunckOps.Application.Commands.ControlPlane.SetNativeVerificationScheduleCommand(
                EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context), databaseId, request.Schedule,
                request.GfsDaily, request.GfsWeekly, request.GfsMonthly, request.GfsHourly, request.GfsYearly, request.Cron, request.MaxBackupMiB), ct);
            return Results.NoContent();
        }).RequireRateLimiting("sensitive");
        // Logical backups of external / cloud-managed databases (RDS, Cloud SQL, Atlas...): history, run now, proof restore, restore into new.
        group.MapGet("/databases/{databaseId:guid}/logical-backups", async (Guid databaseId, IMediator mediator, HttpContext context, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new DunckOps.Application.Commands.ControlPlane.GetLogicalBackupsQuery(
                EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context), databaseId), ct)));
        group.MapPost("/databases/{databaseId:guid}/logical-backups", async (Guid databaseId, IMediator mediator, HttpContext context, CancellationToken ct) =>
        {
            var backupId = await mediator.Send(new DunckOps.Application.Commands.ControlPlane.StartLogicalBackupCommand(
                EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context), databaseId), ct);
            return Results.Accepted($"/api/v1/databases/{databaseId}/logical-backups", new { backupId });
        }).RequireRateLimiting("sensitive");
        group.MapPost("/databases/{databaseId:guid}/logical-backups/{backupId:guid}/verify", async (Guid databaseId, Guid backupId, IMediator mediator, HttpContext context, CancellationToken ct) =>
        {
            await mediator.Send(new DunckOps.Application.Commands.ControlPlane.VerifyLogicalBackupCommand(
                EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context), databaseId, backupId), ct);
            return Results.Accepted();
        }).RequireRateLimiting("sensitive");
        group.MapPost("/databases/{databaseId:guid}/logical-backups/{backupId:guid}/restore", async (Guid databaseId, Guid backupId, LogicalRestoreRequest request,
            IMediator mediator, HttpContext context, CancellationToken ct) =>
        {
            var jobId = await mediator.Send(new DunckOps.Application.Commands.ControlPlane.RestoreLogicalBackupCommand(
                EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context), databaseId, backupId, request.Name, request.Username, request.Password), ct);
            return Results.Accepted($"/api/v1/jobs/{jobId}", new { jobId });
        }).RequireRateLimiting("sensitive");
        group.MapDelete("/databases/{databaseId:guid}/logical-backups/{backupId:guid}", async (Guid databaseId, Guid backupId, IMediator mediator, HttpContext context, CancellationToken ct) =>
        {
            await mediator.Send(new DunckOps.Application.Commands.ControlPlane.DeleteLogicalBackupCommand(
                EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context), databaseId, backupId), ct);
            return Results.NoContent();
        }).RequireRateLimiting("sensitive");
        // Restore into a NEW managed database (latest verified snapshot, or a UTC instant in the sealed window).
        group.MapPost("/databases/{databaseId:guid}/restore-to-new", async (Guid databaseId, RestoreToNewDatabaseRequest request,
            IMediator mediator, HttpContext context, CancellationToken ct) =>
        {
            var result = await mediator.Send(new DunckOps.Application.Commands.Restores.RestoreToNewDatabaseCommand(
                EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context), databaseId, request.Name, request.Username,
                request.Password, request.TargetTimeUtc, request.ProtectionConsent), ct);
            return Results.Accepted($"/api/v1/jobs/{result.JobId}", result);
        }).RequireRateLimiting("sensitive");

        group.MapPost("/databases/test-connection", async (TestTransientDatabaseConnectionRequest request,
            IMediator mediator, HttpContext context, CancellationToken cancellationToken) =>
            Results.Ok(await mediator.Send(new TestTransientDatabaseConnectionCommand(
                EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context),
                new DunckOps.Application.Interfaces.MySqlConnectionParameters(request.Engine, request.Host,
                    request.Port, request.DatabaseName, request.Username, request.Password, request.TlsMode, request.AuthenticationSource)),
                cancellationToken))).RequireRateLimiting("sensitive");

        group.MapGet("/databases", async (int page = 1, int pageSize = 10, string? search = null, IMediator mediator = null!, HttpContext context = null!) =>
        {
            (page, pageSize) = PaginationHelper.Normalize(page, pageSize);
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new ListDatabasesQuery(companyId, userId, null, search, page, pageSize);
            var result = await mediator.Send(query);

            return Results.Ok(result);
        });

        group.MapGet("/projects/{projectId}/databases", async (Guid projectId, int page = 1, int pageSize = 10, string? search = null, IMediator mediator = null!, HttpContext context = null!) =>
        {
            (page, pageSize) = PaginationHelper.Normalize(page, pageSize);
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new ListDatabasesQuery(companyId, userId, projectId, search, page, pageSize);
            var result = await mediator.Send(query);

            return Results.Ok(result);
        });

        group.MapGet("/databases/detect-config/{containerId}", async (string containerId, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new GetDetectedDatabaseConfigQuery(companyId, userId, containerId);
            var result = await mediator.Send(query);

            return Results.Ok(result);
        });

        group.MapGet("/databases/scan-containers", async (IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new ScanVpsContainersQuery(companyId, userId);
            var result = await mediator.Send(query);

            return Results.Ok(result);
        });

        group.MapGet("/databases/postgres-runtime-versions", async (IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);
            return Results.Ok(await mediator.Send(new GetPostgresRuntimeVersionsQuery(companyId, userId)));
        });

        group.MapPost("/databases/postgres-import-preflight", async (
            PostgresImportPreflightApiRequest request,
            DunckOps.Application.Interfaces.IAuthorizationService authorizationService,
            DunckOps.Application.Interfaces.IDockerAgentRunner dockerRunner,
            Microsoft.Extensions.Configuration.IConfiguration configuration,
            HttpContext context,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);
            if (!await authorizationService.HasRoleAtLeastAsync(companyId, userId, "admin", cancellationToken))
            {
                throw new ForbiddenException();
            }

            if (string.IsNullOrWhiteSpace(request.ConnectionString))
            {
                throw new BusinessException(LocalizedText.Select("Informe uma URL de conexão PostgreSQL válida.", "Enter a valid PostgreSQL connection URL."), "postgres_import.connection_required");
            }

            var parsed = ParsePostgresConnectionForPreflight(request.ConnectionString);
            var requestHost = context.Request.Host.Host;
            if (string.IsNullOrWhiteSpace(requestHost) ||
                requestHost.Equals("api", StringComparison.OrdinalIgnoreCase) ||
                requestHost.Equals("dunckops-api", StringComparison.OrdinalIgnoreCase))
            {
                requestHost = null;
            }

            var agentUrl = configuration["DOCKER_AGENT_URL"] ?? "http://localhost:8080";
            var externalHost = string.IsNullOrWhiteSpace(configuration["DOCKER_AGENT_EXTERNAL_HOST"])
                ? (requestHost ?? new System.Uri(agentUrl).Host)
                : configuration["DOCKER_AGENT_EXTERNAL_HOST"];
            var sourceHost = parsed.Host;
            if (string.Equals(sourceHost, "127.0.0.1", System.StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceHost, "localhost", System.StringComparison.OrdinalIgnoreCase) ||
                string.Equals(sourceHost, externalHost, System.StringComparison.OrdinalIgnoreCase) ||
                (requestHost != null && string.Equals(sourceHost, requestHost, System.StringComparison.OrdinalIgnoreCase)))
            {
                sourceHost = "host.docker.internal";
            }

            var preflight = await dockerRunner.PreflightPostgresImportAsync(
                new DunckOps.Application.Interfaces.PostgresImportConnection(
                    sourceHost,
                    parsed.Port,
                    parsed.Database,
                    parsed.Username,
                    parsed.Password),
                cancellationToken);

            return Results.Ok(preflight);
        }).RequireRateLimiting("sensitive");

        group.MapGet("/databases/provisioning-capabilities", async (IMediator mediator, HttpContext context, CancellationToken cancellationToken) =>
            Results.Ok(await mediator.Send(new GetProvisioningCapabilitiesQuery(
                EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context)), cancellationToken)));

        group.MapGet("/databases/{id}", async (Guid id, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new GetDatabaseByIdQuery(companyId, userId, id);
            var result = await mediator.Send(query);

            if (result == null) throw new NotFoundException("Banco de dados não encontrado ou sem permissão.", "database.not_found");

            return Results.Ok(result);
        });

        group.MapPost("/databases/{id:guid}/connection-string", async (Guid id, string? publicHost, IMediator mediator, HttpContext context, CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var result = await mediator.Send(new RevealDatabaseConnectionStringQuery(companyId, userId, id, publicHost), cancellationToken);
            if (result == null)
            {
                throw new NotFoundException(
                    LocalizedText.Select(
                        "Banco de dados não encontrado ou sem permissão de gerenciamento para acessar credenciais.",
                        "Database not found or missing management permission to access credentials."),
                    "database.not_found");
            }

            return Results.Ok(result);
        }).RequireRateLimiting("sensitive");

        group.MapGet("/databases/{id}/pitr-gaps", async (Guid id, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new GetDunckOpsGapsQuery(companyId, userId, id);
            var result = await mediator.Send(query);

            return Results.Ok(result);
        });

        group.MapGet("/databases/{id}/replication-health", async (Guid id, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            return Results.Ok(await mediator.Send(new GetReplicationHealthQuery(companyId, userId, id)));
        });

        group.MapGet("/databases/{id}/compliance-report", async (Guid id, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var query = new GetDatabaseComplianceReportQuery(companyId, userId, id);
            var result = await mediator.Send(query);

            return Results.Ok(result);
        });

        group.MapPost("/projects/{projectId}/databases", async (Guid projectId, CreateDatabaseRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var requestHost = context.Request.Host.Host;
            if (string.IsNullOrWhiteSpace(requestHost) || 
                requestHost.Equals("api", StringComparison.OrdinalIgnoreCase) || 
                requestHost.Equals("dunckops-api", StringComparison.OrdinalIgnoreCase))
            {
                requestHost = null;
            }

            var shouldRunProvisionJob =
                request.IsProvision == true &&
                string.Equals(request.Provider, "docker", StringComparison.OrdinalIgnoreCase) &&
                (string.IsNullOrWhiteSpace(request.Engine) ||
                 string.Equals(request.Engine, "postgres", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(request.Engine, "postgresql", StringComparison.OrdinalIgnoreCase));

            if (shouldRunProvisionJob)
            {
                var jobCommand = new CreateProvisionedDatabaseImportJobCommand(
                    companyId,
                    userId,
                    projectId,
                    request.Name,
                    request.ServerId,
                    request.StorageConfigId,
                    request.ConnectionString,
                    request.EnableBackupEncryption,
                    request.PostgresVersion,
                    request.DbUsername,
                    request.DbPassword,
                    requestHost,
                    request.Engine);
                var restoreJobId = await mediator.Send(jobCommand);

                return Results.Ok(new { restoreJobId });
            }

            var command = new CreateDatabaseInstanceCommand(
                companyId, 
                userId, 
                projectId, 
                request.Name, 
                request.Provider, 
                request.ServerId, 
                request.StorageConfigId, 
                request.ConnectionString, 
                request.Engine, 
                request.EnableBackupEncryption,
                request.IsProvision,
                request.PostgresVersion,
                request.DbUsername,
                request.DbPassword,
                requestHost,
                NativeProtectionIoAccepted: request.NativeProtectionIoAccepted);
            var database = await mediator.Send(command);

            return Results.Created($"/api/v1/databases/{database.Id}", new { databaseInstance = database });
        });

        group.MapPost("/databases/{id}/test", async (Guid id, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new TestDatabaseConnectionCommand(companyId, userId, id);
            var result = await mediator.Send(command);

            return Results.Ok(result);
        });

        group.MapPost("/databases/{id}/restart", async (Guid id, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new RestartDatabaseCommand(companyId, userId, id);
            var result = await mediator.Send(command);

            return result.Success ? Results.Ok(result) : Results.BadRequest(result);
        });

        group.MapGet("/databases/{id:guid}/delayed-standby", async (Guid id, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);
            return Results.Ok(await mediator.Send(new GetDelayedStandbyStatusQuery(companyId, userId, id)));
        });

        group.MapPost("/databases/{id:guid}/delayed-standby", async (Guid id, CreateDelayedStandbyRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);
            var result = await mediator.Send(new CreateDelayedStandbyCommand(companyId, userId, id, request.ApplyDelaySeconds, request.Name));
            return Results.Ok(result);
        });

        group.MapPost("/databases/{id:guid}/delayed-standby/pause", async (Guid id, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);
            return Results.Ok(await mediator.Send(new PauseDelayedStandbyCommand(companyId, userId, id)));
        });

        group.MapPost("/databases/{id:guid}/delayed-standby/resume", async (Guid id, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);
            return Results.Ok(await mediator.Send(new ResumeDelayedStandbyCommand(companyId, userId, id)));
        });

        group.MapPost("/databases/{id:guid}/delayed-standby/delay", async (Guid id, UpdateDelayedStandbyDelayRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);
            return Results.Ok(await mediator.Send(new UpdateDelayedStandbyDelayCommand(companyId, userId, id, request.ApplyDelaySeconds)));
        });

        group.MapPost("/databases/{id:guid}/delayed-standby/promote", async (Guid id, PromoteDelayedStandbyRequest? request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);
            return Results.Ok(await mediator.Send(new PromoteDelayedStandbyCommand(companyId, userId, id, request?.RecoveryTargetTime, request?.CatchUp ?? false)));
        });

        group.MapPost("/databases/{id:guid}/promote", async (Guid id, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new PromoteDatabaseBranchCommand(companyId, userId, id);
            var result = await mediator.Send(command);

            return Results.Ok(result);
        });

        group.MapPut("/databases/{id:guid}/public-access", async (Guid id, UpdateDatabasePublicAccessRequest request, IMediator mediator, HttpContext context) =>
        {
            var command = new UpdateDatabasePublicAccessCommand(EndpointClaims.GetCompanyId(context), EndpointClaims.GetUserId(context), id,
                request.Enabled, request.PublicPort, request.AllowedSources);
            return Results.Ok(await mediator.Send(command));
        });

        group.MapPut("/databases/{id:guid}/compute-profile", async (Guid id, UpdateDatabaseComputeProfileRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new UpdateDatabaseComputeProfileCommand(companyId, userId, id, request.ComputeProfile);
            var result = await mediator.Send(command);

            return Results.Ok(result);
        });

        group.MapDelete("/databases/{id:guid}", async (Guid id, bool? removeFromDocker, bool? deleteBranches, bool? deleteStorageContent, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new DeleteDatabaseCommand(companyId, userId, id, removeFromDocker ?? false, deleteBranches ?? false, deleteStorageContent ?? false);
            var success = await mediator.Send(command);

            if (!success) throw new NotFoundException("Banco de dados não encontrado.", "database.not_found");

            return Results.Ok();
        });

        group.MapPut("/databases/{id:guid}/storage", async (Guid id, UpdateDatabaseStorageRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new UpdateDatabaseStorageCommand(companyId, userId, id, request.StorageConfigId);
            var success = await mediator.Send(command);

            if (!success) throw new NotFoundException("Banco de dados não encontrado.", "database.not_found");

            return Results.Ok(new { success = true });
        });

        group.MapPost("/databases/{masterId:guid}/managed-databases", async (Guid masterId, CreateManagedDatabaseRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new CreateManagedDatabaseCommand(companyId, userId, masterId, request.Name, request.NewUser, request.NewPassword);
            var managedDbId = await mediator.Send(command);

            return Results.Created($"/api/v1/databases/{managedDbId}", new { id = managedDbId });
        });

        group.MapPut("/databases/{id:guid}/encryption", async (Guid id, UpdateDatabaseEncryptionRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var command = new UpdateDatabaseEncryptionCommand(companyId, userId, id, request.EnableEncryption);
            var result = await mediator.Send(command);

            return Results.Ok(result);
        });

        group.MapPost("/projects/{projectId:guid}/storage/import-database", async (Guid projectId, ImportDatabaseFromBucketRequest request, IMediator mediator, HttpContext context) =>
        {
            var companyId = EndpointClaims.GetCompanyId(context);
            var userId = EndpointClaims.GetUserId(context);

            var requestHost = context.Request.Host.Host;
            if (string.IsNullOrWhiteSpace(requestHost) || 
                requestHost.Equals("api", StringComparison.OrdinalIgnoreCase) || 
                requestHost.Equals("dunckops-api", StringComparison.OrdinalIgnoreCase))
            {
                requestHost = null;
            }

            var command = new ImportDatabaseFromBucketCommand(
                companyId,
                userId,
                projectId,
                request.StorageConfigId,
                request.BucketName,
                request.ServerId,
                request.DatabaseInstanceName,
                request.DatabaseName,
                request.Provider,
                request.DbUsername,
                request.DbPassword,
                request.Port,
                request.Host,
                request.PostgresVersion,
                request.BackupPrefix,
                requestHost
            );

            var restoreJobId = await mediator.Send(command);

            return Results.Ok(new { restoreJobId });
        });
    }

    private static DunckOps.Application.Interfaces.PostgresImportConnection ParsePostgresConnectionForPreflight(string connectionString)
    {
        var trimmed = connectionString.Trim();
        var host = "localhost";
        var port = 5432;
        var username = "postgres";
        var password = string.Empty;
        var databaseName = "postgres";

        if (trimmed.Contains("://") && System.Uri.TryCreate(trimmed, System.UriKind.Absolute, out var uri))
        {
            host = string.IsNullOrWhiteSpace(uri.Host) ? "localhost" : uri.Host;
            port = uri.IsDefaultPort ? 5432 : uri.Port;
            databaseName = uri.AbsolutePath.Trim('/');
            if (string.IsNullOrEmpty(databaseName))
            {
                databaseName = "postgres";
            }

            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                var parts = uri.UserInfo.Split(':', 2);
                username = System.Uri.UnescapeDataString(parts[0]);
                if (parts.Length > 1)
                {
                    password = System.Uri.UnescapeDataString(parts[1]);
                }
            }
        }
        else
        {
            var pairs = trimmed
                .Split(';', System.StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Split('=', 2))
                .Where(p => p.Length == 2)
                .ToDictionary(
                    p => p[0].Trim().ToLowerInvariant(),
                    p => p[1].Trim(),
                    System.StringComparer.OrdinalIgnoreCase);

            if (pairs.TryGetValue("host", out var h) || pairs.TryGetValue("server", out h) || pairs.TryGetValue("data source", out h))
            {
                host = h;
            }
            if (pairs.TryGetValue("port", out var pStr) && int.TryParse(pStr, out var parsedPort))
            {
                port = parsedPort;
            }
            if (pairs.TryGetValue("database", out var db) || pairs.TryGetValue("db", out db) || pairs.TryGetValue("initial catalog", out db))
            {
                databaseName = db;
            }
            if (pairs.TryGetValue("username", out var u) || pairs.TryGetValue("user id", out u) || pairs.TryGetValue("user", out u))
            {
                username = u;
            }
            if (pairs.TryGetValue("password", out var pwd) || pairs.TryGetValue("pwd", out pwd))
            {
                password = pwd;
            }
        }

        return new DunckOps.Application.Interfaces.PostgresImportConnection(host, port, databaseName, username, password);
    }
}

public record PostgresImportPreflightApiRequest(string ConnectionString)
{
    public override string ToString() => nameof(PostgresImportPreflightApiRequest);
}

public record CreateDelayedStandbyRequest(int ApplyDelaySeconds, string? Name = null);
public record RestoreToNewDatabaseRequest(string Name, string Username, string Password, string? TargetTimeUtc, bool ProtectionConsent);
public record TestTransientDatabaseConnectionRequest(string Engine, string Host, int Port,
    string DatabaseName, string Username, string Password, string TlsMode = "verify-full", string? AuthenticationSource = null)
{
    public override string ToString() => nameof(TestTransientDatabaseConnectionRequest);
}
public record UpdateDelayedStandbyDelayRequest(int ApplyDelaySeconds);
public record PromoteDelayedStandbyRequest(string? RecoveryTargetTime = null, bool CatchUp = false);
public record CreateDatabaseRequest(
    string Name, 
    string Provider, 
    Guid? ServerId, 
    Guid? StorageConfigId, 
    string? ConnectionString, 
    string? Engine, 
    bool? EnableBackupEncryption = null,
    bool? IsProvision = null,
    string? PostgresVersion = null,
    string? DbUsername = null,
    string? DbPassword = null,
    bool NativeProtectionIoAccepted = false
);
public record CreateManagedDatabaseRequest(string Name, string NewUser, string NewPassword);
public record UpdateDatabaseStorageRequest(Guid? StorageConfigId);
public record UpdateDatabaseEncryptionRequest(bool EnableEncryption);
public record UpdateDatabaseComputeProfileRequest(string ComputeProfile);
public record UpdateDatabasePublicAccessRequest(bool Enabled, int? PublicPort, string? AllowedSources);
public record ImportDatabaseFromBucketRequest(
    Guid StorageConfigId,
    string BucketName,
    Guid? ServerId,
    string DatabaseInstanceName,
    string DatabaseName,
    string Provider,
    string DbUsername,
    string DbPassword,
    int Port = 5432,
    string Host = "localhost",
    string? PostgresVersion = null,
    string? BackupPrefix = null
);

public sealed record RerunProtectionRequest(bool Consent);
public sealed record NativeVerificationScheduleRequest(string Schedule, int? GfsDaily = null, int? GfsWeekly = null, int? GfsMonthly = null, int? GfsHourly = null, int? GfsYearly = null, string? Cron = null, int? MaxBackupMiB = null);

public sealed record LogicalRestoreRequest(string Name, string Username, string Password)
{
    public override string ToString() => nameof(LogicalRestoreRequest);
}
