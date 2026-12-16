using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace DunckOps.Application.Commands.ControlPlane;

public sealed record RemotePostgresBackupDto(Guid Id, Guid ProvisionId, string State, DateTime CreatedAt,
    DateTime? DispatchedAtUtc, DateTime? CompletedAtUtc, DateTime? CheckedAtUtc, string? RuntimeContainerId,
    string? VolumeName, string? ManifestSha256, long? SizeBytes, int? FileCount,
    int? FixtureRowCount, string? FixtureChecksumMd5, DateTime? FixtureCapturedAtUtc);
public sealed record RemotePostgresBackupsDto(bool Enabled, DateTime? WorkerSeenAtUtc, bool WorkerAvailable,
    IReadOnlyList<RemotePostgresBackupDto> Items);
public sealed record QueueRemotePostgresBackupCommand(Guid CompanyId, Guid UserId, Guid ServerId,
    Guid ProvisionId, Guid BackupId, bool LocalStorageAcknowledged) : IRequest<RemotePostgresBackupDto>, IQuotaMutationCommand, IAuditableCommand
{
    public string ActionName => "server.postgresql.backup.queue";
    public string EntityType => "RemotePostgresBackup";
    public Guid? EntityId => BackupId;
    public object? AuditMetadata => new { ServerId, ProvisionId, BackupId, LocalStorageAcknowledged };
}
public sealed record ListRemotePostgresBackupsQuery(Guid CompanyId, Guid UserId, Guid ServerId, Guid ProvisionId)
    : IRequest<RemotePostgresBackupsDto>;
public sealed record ReconcileRemotePostgresBackupCommand(Guid CompanyId, Guid UserId, Guid ServerId, Guid ProvisionId, Guid BackupId)
    : IRequest<RemotePostgresBackupDto>, IAuditableCommand
{
    public string ActionName => "server.postgresql.backup.reconcile";
    public string EntityType => "RemotePostgresBackup";
    public Guid? EntityId => BackupId;
    public object? AuditMetadata => new { ServerId, ProvisionId, BackupId };
}
public interface IRemotePostgresBackupReconciler
{
    Task<RemotePostgresBackupDto> InspectAsync(Guid companyId, Guid backupId, CancellationToken ct);
    Task<RemotePostgresBackupDto> FenceUnstartedAsync(Guid companyId, Guid backupId, CancellationToken ct);
}

public sealed record FenceUnstartedRemotePostgresBackupCommand(Guid CompanyId, Guid UserId, Guid ServerId,
    Guid ProvisionId, Guid BackupId, bool PermanentDispatchFenceAcknowledged) : IRequest<RemotePostgresBackupDto>, IAuditableCommand
{
    public string ActionName => "server.postgresql.backup.fence_unstarted";
    public string EntityType => "RemotePostgresBackup";
    public Guid? EntityId => BackupId;
    public object? AuditMetadata => new { ServerId, ProvisionId, BackupId, PermanentDispatchFenceAcknowledged };
}

public sealed class RemotePostgresBackupHandlers(IApplicationDbContext context, IServerAgentDbContext agents,
    IAuthorizationService authorization, IConfiguration cfg, IRemotePostgresBackupReconciler reconciler)
    : IRequestHandler<QueueRemotePostgresBackupCommand, RemotePostgresBackupDto>,
      IRequestHandler<ListRemotePostgresBackupsQuery, RemotePostgresBackupsDto>,
      IRequestHandler<ReconcileRemotePostgresBackupCommand, RemotePostgresBackupDto>,
      IRequestHandler<FenceUnstartedRemotePostgresBackupCommand, RemotePostgresBackupDto>
{
    public async Task<RemotePostgresBackupDto> Handle(QueueRemotePostgresBackupCommand r, CancellationToken ct)
    {
        await Authorize(r.CompanyId, r.UserId, r.ServerId, r.ProvisionId, ct);
        var previous = await agents.RemotePostgresBackups.AsNoTracking().SingleOrDefaultAsync(x => x.Id == r.BackupId, ct);
        if (previous is not null)
        {
            if (previous.CompanyId != r.CompanyId || previous.ProvisionId != r.ProvisionId || previous.ServerId != r.ServerId ||
                previous.RequestedByUserId != r.UserId || !r.LocalStorageAcknowledged) throw Conflict();
            return Dto(previous);
        }
        if (!Enabled() || r.BackupId == Guid.Empty || !r.LocalStorageAcknowledged) throw Conflict();
        var worker = await SeenAt(ct);
        if (worker is null || worker < DateTime.UtcNow.AddSeconds(-45))
            throw new BusinessException(LocalizedText.Select("Executor de backup remoto indisponível. Nenhum backup foi enfileirado.",
                "Remote backup worker unavailable. No backup was queued."), "remote_postgres.backup_worker_unavailable");
        var source = await agents.RemotePostgresProvisions.AsNoTracking().SingleAsync(x => x.Id == r.ProvisionId && x.CompanyId == r.CompanyId, ct);
        if (source.State != "ready" || source.CataloguedAtUtc is null || source.ContainerId is null || source.Port is null ||
            !await agents.ServerAgentBindings.AsNoTracking().AnyAsync(b => b.Id == source.BindingId && b.CompanyId == r.CompanyId &&
                b.ServerId == r.ServerId && b.AgentInstanceId == source.AgentInstanceId && b.Revision == source.BindingRevision && b.State == "active" && b.IsActive, ct) ||
            await agents.RemotePostgresBackups.AsNoTracking().AnyAsync(x => x.CompanyId == r.CompanyId && x.ProvisionId == r.ProvisionId &&
                (x.State == "queued" || x.State == "dispatching" || x.State == "running" || x.State == "reconciliation_required"), ct)) throw Conflict();
        var row = new RemotePostgresBackup
        {
            Id = r.BackupId, CompanyId = r.CompanyId, ProjectId = source.ProjectId, ServerId = r.ServerId,
            ProvisionId = source.Id, BindingId = source.BindingId, AgentInstanceId = source.AgentInstanceId,
            BindingRevision = source.BindingRevision, RequestedByUserId = r.UserId,
            SourceContainerId = source.ContainerId, SourcePort = source.Port.Value, Image = source.Image, Major = source.Major
        };
        agents.RemotePostgresBackups.Add(row);
        await agents.SaveChangesAsync(ct); // Durable outbox: worker scans queued rows. No enqueue-after-commit gap.
        return Dto(await agents.RemotePostgresBackups.AsNoTracking().SingleAsync(x => x.Id == row.Id && x.CompanyId == r.CompanyId, ct));
    }

    public async Task<RemotePostgresBackupsDto> Handle(ListRemotePostgresBackupsQuery r, CancellationToken ct)
    {
        await Authorize(r.CompanyId, r.UserId, r.ServerId, r.ProvisionId, ct);
        var seen = await SeenAt(ct);
        var rows = await agents.RemotePostgresBackups.AsNoTracking().Where(x => x.CompanyId == r.CompanyId &&
            x.ProvisionId == r.ProvisionId && x.ServerId == r.ServerId).OrderByDescending(x => x.CreatedAt).Take(50).ToListAsync(ct);
        return new(Enabled(), seen, Enabled() && seen >= DateTime.UtcNow.AddSeconds(-45),
            rows.Select(Dto).ToList());
    }

    public async Task<RemotePostgresBackupDto> Handle(ReconcileRemotePostgresBackupCommand r, CancellationToken ct)
    {
        await Authorize(r.CompanyId, r.UserId, r.ServerId, r.ProvisionId, ct);
        if (!await agents.RemotePostgresBackups.AsNoTracking().AnyAsync(x => x.Id == r.BackupId && x.CompanyId == r.CompanyId &&
            x.ProvisionId == r.ProvisionId && x.ServerId == r.ServerId, ct)) throw Conflict();
        return await reconciler.InspectAsync(r.CompanyId, r.BackupId, ct); // Never dispatches queued work.
    }

    public async Task<RemotePostgresBackupDto> Handle(FenceUnstartedRemotePostgresBackupCommand r, CancellationToken ct)
    {
        await Authorize(r.CompanyId, r.UserId, r.ServerId, r.ProvisionId, ct);
        if (!Enabled() || !r.PermanentDispatchFenceAcknowledged ||
            !await agents.RemotePostgresBackups.AsNoTracking().AnyAsync(x => x.Id == r.BackupId && x.CompanyId == r.CompanyId &&
                x.ProvisionId == r.ProvisionId && x.ServerId == r.ServerId, ct)) throw Conflict();
        return await reconciler.FenceUnstartedAsync(r.CompanyId, r.BackupId, ct);
    }

    private async Task Authorize(Guid company, Guid user, Guid server, Guid provision, CancellationToken ct)
    {
        if (!await authorization.HasRoleAtLeastAsync(company, user, "admin", ct) ||
            !await agents.RemotePostgresProvisions.AsNoTracking().AnyAsync(x => x.Id == provision && x.CompanyId == company &&
                x.ServerId == server && x.IsActive && context.Projects.Any(p => p.Id == x.ProjectId && p.CompanyId == company && p.IsActive) &&
                context.Servers.Any(s => s.Id == server && s.CompanyId == company && s.IsActive), ct)) throw new ForbiddenException();
    }
    private bool Enabled() => bool.TryParse(cfg["REMOTE_POSTGRES_BACKUPS_ENABLED"], out var value) && value;
    private Task<DateTime?> SeenAt(CancellationToken ct) => agents.RemotePostgresBackupWorkerHeartbeats.AsNoTracking()
        .Where(x => x.Id == 1).Select(x => (DateTime?)x.SeenAtUtc).SingleOrDefaultAsync(ct);
    public static RemotePostgresBackupDto Dto(RemotePostgresBackup x) => new(x.Id, x.ProvisionId, x.State, x.CreatedAt,
        x.DispatchedAtUtc, x.CompletedAtUtc, x.CheckedAtUtc, x.RuntimeContainerId, x.VolumeName, x.ManifestSha256, x.SizeBytes, x.FileCount,
        x.FixtureRowCount, x.FixtureChecksumMd5, x.FixtureCapturedAtUtc);
    private static BusinessException Conflict() => new(LocalizedText.Select(
        "Backup físico remoto indisponível ou divergente. Confira o consentimento, a identidade e as operações existentes; não repita um resultado incerto.",
        "Remote physical backup unavailable or divergent. Check consent, identity and existing operations; do not retry an uncertain result."),
        "remote_postgres.backup_conflict");
}
