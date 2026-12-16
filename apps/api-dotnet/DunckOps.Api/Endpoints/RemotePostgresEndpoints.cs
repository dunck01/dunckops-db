using DunckOps.Application.Commands.ControlPlane;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace DunckOps.Api.Endpoints;

public sealed class RemotePostgresEndpoints : IEndpoint
{
    public sealed record ReserveRequest(Guid ProjectId, string Name);
    public sealed record QueueBackupRequest(bool LocalStorageAcknowledged);
    public sealed record FenceBackupRequest(bool PermanentDispatchFenceAcknowledged);
    public sealed record ProtectionRequest(Guid StorageConfigId, bool Acknowledged);
    public sealed record ArchiveBackupRequest(Guid BackupId, bool Acknowledged);
    public sealed record StopProtectionRequest(bool Acknowledged);
    public sealed record FenceProtectionRequest(bool PermanentDispatchFenceAcknowledged);
    public sealed record QueueRecoveryRequest(Guid ArchiveId, string TargetName, string? RecoveryTargetLsn, bool IsolatedRecoveryAcknowledged, bool PointInTimeAcknowledged);
    public sealed record QueueStandbyRequest(Guid ArchiveId, string TargetName, bool ArchiveStandbyAcknowledged);
    public sealed record PromoteStandbyRequest(bool PromotionAcknowledged);
    public sealed record RetentionRequest(bool Enabled, int KeepVerifiedBases, bool RemoveExpiredLocalVolumes, bool RetentionAcknowledged);
    public sealed record QueueRestoreRequest(Guid BackupId, string TargetName, bool IsolatedDestinationAcknowledged);
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/servers/{serverId:guid}/remote-postgres")
            .WithTags("Servers").RequireAuthorization().RequireRateLimiting("sensitive");
        group.MapGet("/", async (Guid serverId, IMediator mediator, HttpContext c, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new ListRemotePostgresQuery(EndpointClaims.GetCompanyId(c), EndpointClaims.GetUserId(c), serverId), ct)));
        // Lets the panel hide remote provisioning where the installation keeps it disabled (the default).
        group.MapGet("/provisioning-enabled", (IConfiguration cfg) => Results.Ok(new
        {
            enabled = bool.TryParse(cfg["REMOTE_POSTGRES_PROVISIONING_ENABLED"], out var enabled) && enabled
        }));
        group.MapPost("/{operationId:guid}/reserve", async (Guid serverId, Guid operationId, ReserveRequest r,
            IMediator mediator, HttpContext c, CancellationToken ct) => Results.Ok(await mediator.Send(new ReserveRemotePostgresCommand(
                EndpointClaims.GetCompanyId(c), EndpointClaims.GetUserId(c), serverId, operationId, r.ProjectId, r.Name), ct)))
            .WithMetadata(new RequestSizeLimitAttribute(2048));
        group.MapPost("/{operationId:guid}/execute", async (Guid serverId, Guid operationId, IMediator mediator, HttpContext c, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new RunRemotePostgresCommand(EndpointClaims.GetCompanyId(c), EndpointClaims.GetUserId(c), serverId, operationId, false), ct)));
        group.MapPost("/{operationId:guid}/reconcile", async (Guid serverId, Guid operationId, IMediator mediator, HttpContext c, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new RunRemotePostgresCommand(EndpointClaims.GetCompanyId(c), EndpointClaims.GetUserId(c), serverId, operationId, true), ct)));
        group.MapPost("/{operationId:guid}/catalog", async (Guid serverId, Guid operationId, IMediator mediator, HttpContext c, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new RegisterRemotePostgresCatalogCommand(EndpointClaims.GetCompanyId(c), EndpointClaims.GetUserId(c), serverId, operationId), ct)));
        group.MapPost("/{operationId:guid}/inspect", async (Guid serverId, Guid operationId, IMediator mediator, HttpContext c, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new RunRemotePostgresCommand(EndpointClaims.GetCompanyId(c), EndpointClaims.GetUserId(c), serverId, operationId, true, true), ct)));
        group.MapPost("/{operationId:guid}/seed", async (Guid serverId, Guid operationId, IMediator mediator, HttpContext c, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new SeedRemotePostgresCommand(EndpointClaims.GetCompanyId(c), EndpointClaims.GetUserId(c), serverId, operationId), ct)));
        group.MapGet("/{operationId:guid}/backups", async (Guid serverId, Guid operationId, IMediator mediator, HttpContext c, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new ListRemotePostgresBackupsQuery(EndpointClaims.GetCompanyId(c), EndpointClaims.GetUserId(c), serverId, operationId), ct)));
        group.MapPost("/{operationId:guid}/backups/{backupId:guid}", async (Guid serverId, Guid operationId, Guid backupId,
            QueueBackupRequest r, IMediator mediator, HttpContext c, CancellationToken ct) => Results.Ok(await mediator.Send(
                new QueueRemotePostgresBackupCommand(EndpointClaims.GetCompanyId(c), EndpointClaims.GetUserId(c), serverId, operationId, backupId, r.LocalStorageAcknowledged), ct)))
            .WithMetadata(new RequestSizeLimitAttribute(1024));
        group.MapPost("/{operationId:guid}/backups/{backupId:guid}/reconcile", async (Guid serverId, Guid operationId, Guid backupId,
            IMediator mediator, HttpContext c, CancellationToken ct) => Results.Ok(await mediator.Send(new ReconcileRemotePostgresBackupCommand(
                EndpointClaims.GetCompanyId(c), EndpointClaims.GetUserId(c), serverId, operationId, backupId), ct)));
        group.MapPost("/{operationId:guid}/backups/{backupId:guid}/fence-unstarted", async (Guid serverId, Guid operationId, Guid backupId,
            FenceBackupRequest r, IMediator mediator, HttpContext c, CancellationToken ct) => Results.Ok(await mediator.Send(
                new FenceUnstartedRemotePostgresBackupCommand(EndpointClaims.GetCompanyId(c), EndpointClaims.GetUserId(c), serverId,
                    operationId, backupId, r.PermanentDispatchFenceAcknowledged), ct)))
            .WithMetadata(new RequestSizeLimitAttribute(1024));
        group.MapGet("/{operationId:guid}/restores", async (Guid serverId, Guid operationId, IMediator mediator, HttpContext c, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new ListRemotePostgresRestoresQuery(EndpointClaims.GetCompanyId(c), EndpointClaims.GetUserId(c), serverId, operationId), ct)));
        group.MapPost("/{operationId:guid}/restores/{restoreId:guid}", async (Guid serverId, Guid operationId, Guid restoreId,
            QueueRestoreRequest r, IMediator mediator, HttpContext c, CancellationToken ct) => Results.Ok(await mediator.Send(
                new QueueRemotePostgresRestoreCommand(EndpointClaims.GetCompanyId(c), EndpointClaims.GetUserId(c), serverId, operationId, r.BackupId, restoreId, r.TargetName, r.IsolatedDestinationAcknowledged), ct)))
            .WithMetadata(new RequestSizeLimitAttribute(1024));
        group.MapPost("/{operationId:guid}/restores/{restoreId:guid}/reconcile", async (Guid serverId, Guid operationId, Guid restoreId,
            IMediator mediator, HttpContext c, CancellationToken ct) => Results.Ok(await mediator.Send(new ReconcileRemotePostgresRestoreCommand(
                EndpointClaims.GetCompanyId(c), EndpointClaims.GetUserId(c), serverId, operationId, restoreId), ct)));
        group.MapGet("/{operationId:guid}/protection", async (Guid serverId, Guid operationId, IMediator mediator, HttpContext c, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new ListRemotePostgresProtectionsQuery(EndpointClaims.GetCompanyId(c), EndpointClaims.GetUserId(c), serverId, operationId), ct)));
        group.MapPost("/{operationId:guid}/protection/{protectionId:guid}", async (Guid serverId, Guid operationId, Guid protectionId,
            ProtectionRequest r, IMediator mediator, HttpContext c, CancellationToken ct) => Results.Ok(await mediator.Send(
                new RemotePostgresProtectionCommand(EndpointClaims.GetCompanyId(c), EndpointClaims.GetUserId(c), serverId, operationId,
                    protectionId, "queue", r.StorageConfigId, Acknowledged: r.Acknowledged), ct)))
            .WithMetadata(new RequestSizeLimitAttribute(1024));
        group.MapPost("/{operationId:guid}/protection/{protectionId:guid}/reconcile", async (Guid serverId, Guid operationId, Guid protectionId,
            IMediator mediator, HttpContext c, CancellationToken ct) => Results.Ok(await mediator.Send(
                new RemotePostgresProtectionCommand(EndpointClaims.GetCompanyId(c), EndpointClaims.GetUserId(c), serverId, operationId, protectionId, "reconcile"), ct)));
        group.MapPost("/{operationId:guid}/protection/{protectionId:guid}/backups", async (Guid serverId, Guid operationId, Guid protectionId,
            ArchiveBackupRequest r, IMediator mediator, HttpContext c, CancellationToken ct) => Results.Ok(await mediator.Send(
                new RemotePostgresProtectionCommand(EndpointClaims.GetCompanyId(c), EndpointClaims.GetUserId(c), serverId, operationId,
                    protectionId, "archive-backup", BackupId: r.BackupId, Acknowledged: r.Acknowledged), ct)))
            .WithMetadata(new RequestSizeLimitAttribute(1024));
        group.MapPost("/{operationId:guid}/protection/{protectionId:guid}/stop", async (Guid serverId, Guid operationId, Guid protectionId,
            StopProtectionRequest r, IMediator mediator, HttpContext c, CancellationToken ct) => Results.Ok(await mediator.Send(
                new RemotePostgresProtectionCommand(EndpointClaims.GetCompanyId(c), EndpointClaims.GetUserId(c), serverId, operationId,
                    protectionId, "stop", Acknowledged: r.Acknowledged), ct)))
            .WithMetadata(new RequestSizeLimitAttribute(1024));
        group.MapPost("/{operationId:guid}/protection/{protectionId:guid}/fence-unstarted", async (Guid serverId, Guid operationId, Guid protectionId,
            FenceProtectionRequest r, IMediator mediator, HttpContext c, CancellationToken ct) => Results.Ok(await mediator.Send(
                new FenceUnstartedRemotePostgresProtectionCommand(EndpointClaims.GetCompanyId(c), EndpointClaims.GetUserId(c), serverId, operationId,
                    protectionId, r.PermanentDispatchFenceAcknowledged), ct)))
            .WithMetadata(new RequestSizeLimitAttribute(1024));
        group.MapGet("/{operationId:guid}/recovery", async (Guid serverId, Guid operationId, IMediator mediator, HttpContext c, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new ListRemotePostgresRecoveryQuery(EndpointClaims.GetCompanyId(c), EndpointClaims.GetUserId(c), serverId, operationId), ct)));
        group.MapPost("/{operationId:guid}/recovery/{recoveryId:guid}", async (Guid serverId, Guid operationId, Guid recoveryId, QueueRecoveryRequest r,
            IMediator mediator, HttpContext c, CancellationToken ct) => Results.Ok(await mediator.Send(new QueueRemotePostgresRecoveryCommand(
                EndpointClaims.GetCompanyId(c), EndpointClaims.GetUserId(c), serverId, operationId, recoveryId, r.ArchiveId, r.TargetName,
                r.RecoveryTargetLsn, r.IsolatedRecoveryAcknowledged, r.PointInTimeAcknowledged), ct)))
            .WithMetadata(new RequestSizeLimitAttribute(2048));
        group.MapPost("/{operationId:guid}/recovery/{recoveryId:guid}/reconcile", async (Guid serverId, Guid operationId, Guid recoveryId,
            IMediator mediator, HttpContext c, CancellationToken ct) => Results.Ok(await mediator.Send(new ReconcileRemotePostgresRecoveryCommand(
                EndpointClaims.GetCompanyId(c), EndpointClaims.GetUserId(c), serverId, operationId, recoveryId), ct)));
        group.MapPost("/{operationId:guid}/standby/{standbyId:guid}", async (Guid serverId, Guid operationId, Guid standbyId, QueueStandbyRequest r,
            IMediator mediator, HttpContext c, CancellationToken ct) => Results.Ok(await mediator.Send(new QueueRemotePostgresStandbyCommand(
                EndpointClaims.GetCompanyId(c), EndpointClaims.GetUserId(c), serverId, operationId, standbyId, r.ArchiveId, r.TargetName, r.ArchiveStandbyAcknowledged), ct)))
            .WithMetadata(new RequestSizeLimitAttribute(2048));
        group.MapPost("/{operationId:guid}/standby/{standbyId:guid}/promote", async (Guid serverId, Guid operationId, Guid standbyId, PromoteStandbyRequest r,
            IMediator mediator, HttpContext c, CancellationToken ct) => Results.Ok(await mediator.Send(new PromoteRemotePostgresStandbyCommand(
                EndpointClaims.GetCompanyId(c), EndpointClaims.GetUserId(c), serverId, operationId, standbyId, r.PromotionAcknowledged), ct)))
            .WithMetadata(new RequestSizeLimitAttribute(1024));
        group.MapPost("/{operationId:guid}/retention", async (Guid serverId, Guid operationId, RetentionRequest r, IMediator mediator, HttpContext c, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new SetRemotePostgresRetentionCommand(EndpointClaims.GetCompanyId(c), EndpointClaims.GetUserId(c), serverId, operationId,
                r.Enabled, r.KeepVerifiedBases, r.RemoveExpiredLocalVolumes, r.RetentionAcknowledged), ct)))
            .WithMetadata(new RequestSizeLimitAttribute(1024));
        app.MapGet("/api/v1/remote-postgres/catalog", async (Guid? projectId, IMediator mediator, HttpContext c, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new ListRemotePostgresCatalogQuery(EndpointClaims.GetCompanyId(c), EndpointClaims.GetUserId(c), projectId), ct)))
            .WithTags("Servers").RequireAuthorization().RequireRateLimiting("sensitive");
    }
}
