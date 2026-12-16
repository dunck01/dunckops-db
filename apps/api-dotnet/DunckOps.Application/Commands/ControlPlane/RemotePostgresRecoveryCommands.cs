using System.Security.Cryptography;
using System.Text.RegularExpressions;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Interfaces;
using DunckOps.Domain;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace DunckOps.Application.Commands.ControlPlane;

public sealed record RemotePostgresCoverageDto(string Status, string? StartLsn, string? EndLsn, string? CoveredUntilLsn, int VerifiedSegments, int GapCount);
public sealed record RemotePostgresRecoveryDto(Guid Id, Guid ProtectionId, Guid BackupId, Guid ArchiveId, string TargetName,
    string? RecoveryTargetLsn, string State, DateTime CreatedAt, DateTime? DispatchedAtUtc, DateTime? CompletedAtUtc,
    string? TargetContainerId, int? TargetPort, string? TargetVolumeName, string? ReplayLsn);
public sealed record RemotePostgresStandbyDto(Guid Id, Guid ProtectionId, Guid BackupId, string TargetName, string State,
    DateTime CreatedAt, string? TargetContainerId, int? TargetPort, string? ReplayLsn);
public sealed record RemotePostgresRetentionDto(bool Enabled, int KeepVerifiedBases, bool RemoveExpiredLocalVolumes, IReadOnlyList<RemotePostgresRetentionActionDto> Actions);
public sealed record RemotePostgresRetentionActionDto(Guid Id, Guid ArchiveId, string State, string? ResultCode);
public sealed record RemotePostgresRecoveryBaseDto(Guid Id, Guid BackupId, string? StartLsn, string? EndLsn);
public sealed record RemotePostgresRecoveryStatusDto(bool Enabled, bool WorkerAvailable,
    RemotePostgresCoverageDto Coverage, Guid? FenceProtectionId, IReadOnlyList<RemotePostgresRecoveryBaseDto> Bases,
    IReadOnlyList<RemotePostgresRecoveryDto> Recoveries, IReadOnlyList<RemotePostgresStandbyDto> Standbys,
    RemotePostgresRetentionDto Retention);

public sealed record ListRemotePostgresRecoveryQuery(Guid CompanyId, Guid UserId, Guid ServerId, Guid ProvisionId) : IRequest<RemotePostgresRecoveryStatusDto>;
public sealed record QueueRemotePostgresRecoveryCommand(Guid CompanyId, Guid UserId, Guid ServerId, Guid ProvisionId, Guid RecoveryId,
    Guid ArchiveId, string TargetName, string? RecoveryTargetLsn, bool IsolatedRecoveryAcknowledged, bool PointInTimeAcknowledged)
    : IRequest<RemotePostgresRecoveryDto>, IQuotaMutationCommand, IAuditableCommand
{
    public string ActionName => "server.postgresql.recovery.queue";
    public string EntityType => "RemotePostgresRecovery";
    public Guid? EntityId => RecoveryId;
    public object? AuditMetadata => new { ServerId, ProvisionId, RecoveryId, ArchiveId, TargetName, RecoveryTargetLsn, IsolatedRecoveryAcknowledged, PointInTimeAcknowledged };
}
public sealed record ReconcileRemotePostgresRecoveryCommand(Guid CompanyId, Guid UserId, Guid ServerId, Guid ProvisionId, Guid RecoveryId)
    : IRequest<RemotePostgresRecoveryDto>, IAuditableCommand
{
    public string ActionName => "server.postgresql.recovery.reconcile";
    public string EntityType => "RemotePostgresRecovery";
    public Guid? EntityId => RecoveryId;
    public object? AuditMetadata => new { ServerId, ProvisionId, RecoveryId };
}
public sealed record QueueRemotePostgresStandbyCommand(Guid CompanyId, Guid UserId, Guid ServerId, Guid ProvisionId, Guid StandbyId,
    Guid ArchiveId, string TargetName, bool ArchiveStandbyAcknowledged) : IRequest<RemotePostgresStandbyDto>, IQuotaMutationCommand, IAuditableCommand
{
    public string ActionName => "server.postgresql.standby.queue";
    public string EntityType => "RemotePostgresStandby";
    public Guid? EntityId => StandbyId;
    public object? AuditMetadata => new { ServerId, ProvisionId, StandbyId, ArchiveId, TargetName, ArchiveStandbyAcknowledged };
}
public sealed record PromoteRemotePostgresStandbyCommand(Guid CompanyId, Guid UserId, Guid ServerId, Guid ProvisionId, Guid StandbyId, bool PromotionAcknowledged)
    : IRequest<RemotePostgresStandbyDto>, IAuditableCommand
{
    public string ActionName => "server.postgresql.standby.promote";
    public string EntityType => "RemotePostgresStandby";
    public Guid? EntityId => StandbyId;
    public object? AuditMetadata => new { ServerId, ProvisionId, StandbyId, PromotionAcknowledged };
}
public sealed record SetRemotePostgresRetentionCommand(Guid CompanyId, Guid UserId, Guid ServerId, Guid ProvisionId, bool Enabled,
    int KeepVerifiedBases, bool RemoveExpiredLocalVolumes, bool RetentionAcknowledged) : IRequest<RemotePostgresRetentionDto>, IAuditableCommand
{
    public string ActionName => "server.postgresql.retention.set";
    public string EntityType => "RemotePostgresRetentionPolicy";
    public Guid? EntityId => ProvisionId;
    public object? AuditMetadata => new { ServerId, ProvisionId, Enabled, KeepVerifiedBases, RemoveExpiredLocalVolumes, RetentionAcknowledged };
}
public sealed record FenceUnstartedRemotePostgresProtectionCommand(Guid CompanyId, Guid UserId, Guid ServerId, Guid ProvisionId, Guid ProtectionId,
    bool PermanentDispatchFenceAcknowledged) : IRequest<RemotePostgresProtectionDto>, IAuditableCommand
{
    public string ActionName => "server.postgresql.protection.fence_unstarted";
    public string EntityType => "RemotePostgresProtection";
    public Guid? EntityId => ProtectionId;
    public object? AuditMetadata => new { ServerId, ProvisionId, ProtectionId, PermanentDispatchFenceAcknowledged };
}

public interface IRemotePostgresRecoveryReconciler
{
    Task InspectRecoveryAsync(Guid companyId, Guid recoveryId, CancellationToken ct);
    Task PromoteAsync(Guid companyId, Guid standbyId, CancellationToken ct);
    Task ApplyRetentionAsync(CancellationToken ct);
}

public sealed class RemotePostgresRecoveryHandlers(
    IApplicationDbContext context, IServerAgentDbContext agents, IAuthorizationService authorization, IEncryptionService encryption, IConfiguration cfg, IRemotePostgresRecoveryReconciler reconciler,
    IRemotePostgresProtectionReconciler protection)
    : IRequestHandler<ListRemotePostgresRecoveryQuery, RemotePostgresRecoveryStatusDto>,
      IRequestHandler<QueueRemotePostgresRecoveryCommand, RemotePostgresRecoveryDto>,
      IRequestHandler<ReconcileRemotePostgresRecoveryCommand, RemotePostgresRecoveryDto>,
      IRequestHandler<QueueRemotePostgresStandbyCommand, RemotePostgresStandbyDto>,
      IRequestHandler<PromoteRemotePostgresStandbyCommand, RemotePostgresStandbyDto>,
      IRequestHandler<SetRemotePostgresRetentionCommand, RemotePostgresRetentionDto>,
      IRequestHandler<FenceUnstartedRemotePostgresProtectionCommand, RemotePostgresProtectionDto>
{
    public async Task<RemotePostgresRecoveryStatusDto> Handle(ListRemotePostgresRecoveryQuery r, CancellationToken ct)
    {
        var source = await Authorize(r.CompanyId, r.UserId, r.ServerId, r.ProvisionId, ct);
        var protectionRow = await agents.RemotePostgresProtections.AsNoTracking()
            .Where(x => x.CompanyId == r.CompanyId && x.ProvisionId == source.Id).OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
        var archives = protectionRow is null ? [] : await agents.RemotePostgresArchives.AsNoTracking()
            .Where(x => x.CompanyId == r.CompanyId && x.ProtectionId == protectionRow.Id).ToListAsync(ct);
        var bases = archives.Where(x => x.Kind == "base_backup" && x.State == "verified" && x.StartLsn is not null).OrderByDescending(x => x.VerifiedAtUtc).FirstOrDefault();
        var assessment = RemotePostgresWalCoverage.Assess(protectionRow?.WalSegmentBytes, protectionRow?.Timeline, bases?.StartLsn, bases?.EndLsn,
            archives.Where(x => x.Kind == "wal" && x.State == "verified").Select(x => x.NativeName), null);
        var recoveries = await agents.RemotePostgresRecoveries.AsNoTracking().Where(x => x.CompanyId == r.CompanyId && x.ProvisionId == source.Id)
            .OrderByDescending(x => x.CreatedAt).Take(20).ToListAsync(ct);
        var standbys = await agents.RemotePostgresStandbys.AsNoTracking().Where(x => x.CompanyId == r.CompanyId && x.ProvisionId == source.Id)
            .OrderByDescending(x => x.CreatedAt).Take(20).ToListAsync(ct);
        var policy = await agents.RemotePostgresRetentionPolicies.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == r.CompanyId && x.ProvisionId == source.Id, ct);
        var actions = policy is null ? [] : await agents.RemotePostgresRetentionActions.AsNoTracking()
            .Where(x => x.CompanyId == r.CompanyId && x.ProvisionId == source.Id).OrderByDescending(x => x.CreatedAt).Take(20).ToListAsync(ct);
        return new(Enabled(), await Worker(ct),
            new(assessment.Status, assessment.StartLsn, assessment.EndLsn, assessment.CoveredUntilLsn, assessment.VerifiedSegments, assessment.GapCount),
            protectionRow?.State == "reconciliation_required" && protectionRow.RuntimeContainerId is null ? protectionRow.Id : null,
            archives.Where(x => x.Kind == "base_backup" && x.State == "verified").Select(x => new RemotePostgresRecoveryBaseDto(x.Id, x.BackupId ?? Guid.Empty, x.StartLsn, x.EndLsn)).ToList(),
            recoveries.Select(Dto).ToList(), standbys.Select(StandbyDto).ToList(),
            new(policy?.Enabled == true, policy?.KeepVerifiedBases ?? 2, policy?.RemoveExpiredLocalVolumes == true,
                actions.Select(x => new RemotePostgresRetentionActionDto(x.Id, x.ArchiveId, x.State, x.ResultCode)).ToList()));
    }

    public async Task<RemotePostgresRecoveryDto> Handle(QueueRemotePostgresRecoveryCommand r, CancellationToken ct)
    {
        var source = await Authorize(r.CompanyId, r.UserId, r.ServerId, r.ProvisionId, ct);
        var previous = await agents.RemotePostgresRecoveries.AsNoTracking().SingleOrDefaultAsync(x => x.Id == r.RecoveryId, ct);
        if (previous is not null)
        {
            if (previous.CompanyId != r.CompanyId || previous.ProvisionId != source.Id || previous.ArchiveId != r.ArchiveId || previous.TargetName != r.TargetName ||
                previous.RecoveryTargetLsn != NormalizeLsn(r.RecoveryTargetLsn) || previous.RequestedByUserId != r.UserId) throw Conflict();
            return Dto(previous);
        }
        if (!Enabled() || !r.IsolatedRecoveryAcknowledged || !await Worker(ct)) throw Unavailable();
        if (!Regex.IsMatch(r.TargetName, @"\A[a-z][a-z0-9_]{0,62}\z") || r.TargetName == source.Name) throw Conflict();
        var target = NormalizeLsn(r.RecoveryTargetLsn);
        if (target is not null && !r.PointInTimeAcknowledged) throw Conflict();
        var archive = await RequireBase(r.CompanyId, source.Id, r.ArchiveId, ct);
        var protectionRow = await agents.RemotePostgresProtections.AsNoTracking().SingleAsync(x => x.Id == archive.ProtectionId && x.CompanyId == r.CompanyId, ct);
        var wal = await agents.RemotePostgresArchives.AsNoTracking().Where(x => x.ProtectionId == protectionRow.Id && x.Kind == "wal" && x.State == "verified")
            .Select(x => x.NativeName).ToListAsync(ct);
        var coverage = RemotePostgresWalCoverage.Assess(protectionRow.WalSegmentBytes, protectionRow.Timeline, archive.StartLsn, archive.EndLsn, wal, target);
        if (archive.StartLsn is null || archive.EndLsn is null || (target is not null && coverage.Status != "covered"))
            throw new BusinessException(LocalizedText.Select(
                "O ponto pedido não está coberto por WAL verificado contínuo. Nenhum restore foi enfileirado.",
                "The requested point is not covered by contiguous verified WAL. No restore was queued."), "remote_postgres.recovery_not_covered");
        if (await agents.RemotePostgresRecoveries.AnyAsync(x => x.CompanyId == r.CompanyId && x.ProvisionId == source.Id &&
            (x.State == "queued" || x.State == "dispatching" || x.State == "running" || x.State == "reconciliation_required"), ct)) throw Conflict();
        _ = await context.Companies.SingleAsync(x => x.Id == r.CompanyId && x.IsActive, ct);
        var row = new RemotePostgresRecovery
        {
            Id = r.RecoveryId, CompanyId = r.CompanyId, ProjectId = source.ProjectId, ServerId = r.ServerId, ProvisionId = source.Id,
            ProtectionId = protectionRow.Id, BackupId = archive.BackupId!.Value, ArchiveId = archive.Id, BindingId = source.BindingId,
            AgentInstanceId = source.AgentInstanceId, BindingRevision = source.BindingRevision, RequestedByUserId = r.UserId,
            TargetName = r.TargetName, Image = source.Image, Major = source.Major, RecoveryTargetLsn = target, Revision = 1,
            EncryptedPassword = encryption.Encrypt(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)))
        };
        agents.RemotePostgresRecoveries.Add(row);
        await agents.SaveChangesAsync(ct);
        return Dto(row);
    }

    public async Task<RemotePostgresRecoveryDto> Handle(ReconcileRemotePostgresRecoveryCommand r, CancellationToken ct)
    {
        await Authorize(r.CompanyId, r.UserId, r.ServerId, r.ProvisionId, ct);
        await reconciler.InspectRecoveryAsync(r.CompanyId, r.RecoveryId, ct);
        return Dto(await agents.RemotePostgresRecoveries.AsNoTracking().SingleAsync(x => x.Id == r.RecoveryId && x.CompanyId == r.CompanyId, ct));
    }

    public async Task<RemotePostgresStandbyDto> Handle(QueueRemotePostgresStandbyCommand r, CancellationToken ct)
    {
        var source = await Authorize(r.CompanyId, r.UserId, r.ServerId, r.ProvisionId, ct);
        var previous = await agents.RemotePostgresStandbys.AsNoTracking().SingleOrDefaultAsync(x => x.Id == r.StandbyId, ct);
        if (previous is not null)
        {
            if (previous.CompanyId != r.CompanyId || previous.ArchiveId != r.ArchiveId || previous.TargetName != r.TargetName) throw Conflict();
            return StandbyDto(previous);
        }
        if (!Enabled() || !r.ArchiveStandbyAcknowledged || !await Worker(ct)) throw Unavailable();
        if (!Regex.IsMatch(r.TargetName, @"\A[a-z][a-z0-9_]{0,62}\z") || r.TargetName == source.Name) throw Conflict();
        var archive = await RequireBase(r.CompanyId, source.Id, r.ArchiveId, ct);
        if (archive.StartLsn is null) throw new BusinessException(LocalizedText.Select(
            "A faixa WAL do manifesto ainda não foi lida. Reconcile a coleta antes de criar o espelho.",
            "The manifest WAL range has not been read. Reconcile collection before creating the standby."), "remote_postgres.recovery_not_covered");
        if (await agents.RemotePostgresStandbys.AnyAsync(x => x.CompanyId == r.CompanyId && x.ProvisionId == source.Id &&
            x.State != "promoted" && x.State != "failed", ct)) throw Conflict();
        _ = await context.Companies.SingleAsync(x => x.Id == r.CompanyId && x.IsActive, ct);
        var row = new RemotePostgresStandby
        {
            Id = r.StandbyId, CompanyId = r.CompanyId, ProjectId = source.ProjectId, ServerId = r.ServerId, ProvisionId = source.Id,
            ProtectionId = archive.ProtectionId, BackupId = archive.BackupId!.Value, ArchiveId = archive.Id, BindingId = source.BindingId,
            AgentInstanceId = source.AgentInstanceId, BindingRevision = source.BindingRevision, RequestedByUserId = r.UserId,
            TargetName = r.TargetName, Image = source.Image, Major = source.Major, Revision = 1,
            EncryptedPassword = encryption.Encrypt(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)))
        };
        agents.RemotePostgresStandbys.Add(row);
        await agents.SaveChangesAsync(ct);
        return StandbyDto(row);
    }

    public async Task<RemotePostgresStandbyDto> Handle(PromoteRemotePostgresStandbyCommand r, CancellationToken ct)
    {
        await Authorize(r.CompanyId, r.UserId, r.ServerId, r.ProvisionId, ct);
        if (!r.PromotionAcknowledged) throw Conflict();
        await reconciler.PromoteAsync(r.CompanyId, r.StandbyId, ct);
        return StandbyDto(await agents.RemotePostgresStandbys.AsNoTracking().SingleAsync(x => x.Id == r.StandbyId && x.CompanyId == r.CompanyId, ct));
    }

    public async Task<RemotePostgresRetentionDto> Handle(SetRemotePostgresRetentionCommand r, CancellationToken ct)
    {
        var source = await Authorize(r.CompanyId, r.UserId, r.ServerId, r.ProvisionId, ct);
        if (!r.RetentionAcknowledged || r.KeepVerifiedBases is < 1 or > 30) throw Conflict();
        var policy = await agents.RemotePostgresRetentionPolicies.SingleOrDefaultAsync(x => x.CompanyId == r.CompanyId && x.ProvisionId == source.Id, ct);
        if (policy is null)
        {
            policy = new RemotePostgresRetentionPolicy { Id = Guid.NewGuid(), CompanyId = r.CompanyId, ProvisionId = source.Id, Revision = 1 };
            agents.RemotePostgresRetentionPolicies.Add(policy);
        }
        policy.Enabled = r.Enabled;
        policy.KeepVerifiedBases = r.KeepVerifiedBases;
        policy.RemoveExpiredLocalVolumes = r.RemoveExpiredLocalVolumes;
        policy.Revision++;
        await agents.SaveChangesAsync(ct);
        return new(policy.Enabled, policy.KeepVerifiedBases, policy.RemoveExpiredLocalVolumes, []);
    }

    public async Task<RemotePostgresProtectionDto> Handle(FenceUnstartedRemotePostgresProtectionCommand r, CancellationToken ct)
    {
        await Authorize(r.CompanyId, r.UserId, r.ServerId, r.ProvisionId, ct);
        if (!r.PermanentDispatchFenceAcknowledged) throw Conflict();
        await protection.FenceUnstartedAsync(r.CompanyId, r.ProtectionId, ct);
        var row = await agents.RemotePostgresProtections.AsNoTracking().SingleAsync(x => x.Id == r.ProtectionId && x.CompanyId == r.CompanyId, ct);
        var items = await agents.RemotePostgresArchives.AsNoTracking().Where(x => x.ProtectionId == row.Id).OrderByDescending(x => x.CreatedAt).Take(100)
            .Select(x => new RemotePostgresArchiveDto(x.Id, x.BackupId, x.Kind, x.NativeName, x.State, x.ObjectKey, x.BindingSha256,
                x.PlainSha256, x.CipherSha256, x.PlainBytes, x.CipherBytes, x.VerifiedAtUtc)).ToListAsync(ct);
        return new(row.Id, row.StorageConfigId, row.State, row.CreatedAt, row.DispatchedAtUtc, row.CheckedAtUtc, row.RuntimeContainerId,
            row.VolumeName, row.SystemIdentifier, row.Timeline, row.WalSegmentBytes, items);
    }

    private async Task<RemotePostgresArchive> RequireBase(Guid company, Guid provision, Guid archiveId, CancellationToken ct)
    {
        var archive = await agents.RemotePostgresArchives.AsNoTracking().SingleOrDefaultAsync(x => x.Id == archiveId && x.CompanyId == company && x.Kind == "base_backup", ct);
        var protectionRow = archive is null ? null : await agents.RemotePostgresProtections.AsNoTracking().SingleOrDefaultAsync(x => x.Id == archive.ProtectionId && x.ProvisionId == provision, ct);
        if (archive is null || protectionRow is null || archive.State != "verified" || archive.BackupId is null || archive.PlainSha256 is null || protectionRow.Major != "17")
            throw Conflict();
        return archive;
    }
    private async Task<RemotePostgresProvision> Authorize(Guid company, Guid user, Guid server, Guid source, CancellationToken ct)
    {
        if (!await authorization.HasRoleAtLeastAsync(company, user, "admin", ct)) throw new ForbiddenException();
        return await agents.RemotePostgresProvisions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == source && x.CompanyId == company && x.ServerId == server && x.IsActive, ct)
            ?? throw new ForbiddenException();
    }
    private bool Enabled() => bool.TryParse(cfg["REMOTE_POSTGRES_PROTECTION_ENABLED"], out var value) && value;
    private async Task<bool> Worker(CancellationToken ct) => await agents.RemotePostgresBackupWorkerHeartbeats.AsNoTracking()
        .AnyAsync(x => x.Id == 1 && x.SeenAtUtc >= DateTime.UtcNow.AddSeconds(-45), ct);
    private static string? NormalizeLsn(string? value) => string.IsNullOrWhiteSpace(value) ? null :
        RemotePostgresWalCoverage.TryParseLsn(value, out var lsn) ? RemotePostgresWalCoverage.FormatLsn(lsn) : throw Conflict();
    private static RemotePostgresRecoveryDto Dto(RemotePostgresRecovery x) => new(x.Id, x.ProtectionId, x.BackupId, x.ArchiveId, x.TargetName,
        x.RecoveryTargetLsn, x.State, x.CreatedAt, x.DispatchedAtUtc, x.CompletedAtUtc, x.TargetContainerId, x.TargetPort, x.TargetVolumeName, x.ReplayLsn);
    private static RemotePostgresStandbyDto StandbyDto(RemotePostgresStandby x) => new(x.Id, x.ProtectionId, x.BackupId, x.TargetName, x.State,
        x.CreatedAt, x.TargetContainerId, x.TargetPort, x.ReplayLsn);
    private static BusinessException Conflict() => new(LocalizedText.Select(
        "Recuperação PostgreSQL indisponível ou divergente. Preserve os recursos e reconcilie sem repetir a mutação.",
        "PostgreSQL recovery is unavailable or divergent. Preserve resources and reconcile without repeating the mutation."), "remote_postgres.recovery_conflict");
    private static BusinessException Unavailable() => new(LocalizedText.Select(
        "Executor indisponível. Nenhuma recuperação foi enfileirada.",
        "Worker unavailable. No recovery was queued."), "remote_postgres.recovery_worker_unavailable");
}
