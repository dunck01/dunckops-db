using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using DunckOps.Application.Commands.ControlPlane;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace DunckOps.Infrastructure.Services;

public sealed class RemotePostgresProtectionExecutor(ApplicationDbContext db, IEncryptionService encryption,
    IRemotePostgresWalRunner runner, RemotePostgresArchiveStore store, IConfiguration cfg)
    : IRemotePostgresProtectionReconciler
{
    public async Task PumpAsync(CancellationToken ct)
    {
        if (!bool.TryParse(cfg["REMOTE_POSTGRES_PROTECTION_ENABLED"], out var enabled) || !enabled) return;
        var rows = await db.RemotePostgresProtections.AsNoTracking().OrderBy(x => x.CheckedAtUtc ?? x.CreatedAt)
            .Take(10).Select(x => new { x.CompanyId, x.Id }).ToListAsync(ct);
        foreach (var row in rows)
        {
            try { await ProcessAsync(row.CompanyId, row.Id, true, ct); }
            catch (Exception ex) when (ex is not OutOfMemoryException && !ct.IsCancellationRequested)
            {
                Console.Error.WriteLine($"[remote-postgres-protection] id={row.Id:D} failureType={ex.GetType().Name}");
                await db.RemotePostgresProtections.Where(x => x.Id == row.Id && x.CompanyId == row.CompanyId && x.State == "queued")
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.CheckedAtUtc, DateTime.UtcNow).SetProperty(x => x.Revision, x => x.Revision + 1), ct);
            }
        }
    }
    public Task InspectAsync(Guid companyId, Guid protectionId, CancellationToken ct) => ProcessAsync(companyId, protectionId, false, ct);

    public async Task StopAsync(Guid companyId, Guid protectionId, CancellationToken ct)
    {
        var row = await db.RemotePostgresProtections.AsNoTracking().SingleAsync(x => x.Id == protectionId && x.CompanyId == companyId, ct);
        if (row.State != "collecting") { await InspectAsync(companyId, protectionId, ct); return; }
        var won = await db.RemotePostgresProtections.Where(x => x.Id == row.Id && x.CompanyId == companyId && x.State == "collecting" && x.Revision == row.Revision)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "stop_requested").SetProperty(x => x.Revision, x => x.Revision + 1), ct);
        if (won != 1) return;
        var source = await db.RemotePostgresProvisions.AsNoTracking().SingleAsync(x => x.Id == row.ProvisionId && x.CompanyId == companyId, ct);
        // Single stop dispatch, never repeated. The agent re-proves helper ownership before stopping it.
        try { await runner.StopAsync(Target(row, source, false), ct); }
        catch (Exception ex) when (ex is not OutOfMemoryException && !ct.IsCancellationRequested)
        { Console.Error.WriteLine($"[remote-postgres-protection] id={row.Id:D} stopFailure={ex.GetType().Name}"); }
        await InspectAsync(companyId, protectionId, ct);
    }

    private async Task ProcessAsync(Guid company, Guid id, bool allowDispatch, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null) throw new InvalidOperationException("Protection dispatch requires autocommit fencing.");
        var row = await db.RemotePostgresProtections.AsNoTracking().SingleAsync(x => x.Id == id && x.CompanyId == company, ct);
        if (row.State == "queued" && !allowDispatch) return;
        var source = await db.RemotePostgresProvisions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == row.ProvisionId && x.CompanyId == company && x.IsActive, ct);
        var valid = source is not null && source.CataloguedAtUtc is not null && source.State == "ready" &&
            source.ProjectId == row.ProjectId && source.ServerId == row.ServerId && source.BindingId == row.BindingId &&
            source.AgentInstanceId == row.AgentInstanceId && source.BindingRevision == row.BindingRevision &&
            source.ContainerId == row.SourceContainerId && source.Port == row.SourcePort && source.Image == row.Image && source.Major == row.Major &&
            await db.Projects.AsNoTracking().AnyAsync(x => x.Id == row.ProjectId && x.CompanyId == company && x.IsActive, ct) &&
            await db.Servers.AsNoTracking().AnyAsync(x => x.Id == row.ServerId && x.CompanyId == company && x.IsActive, ct) &&
            await db.ServerAgentBindings.AsNoTracking().AnyAsync(x => x.Id == row.BindingId && x.CompanyId == company && x.ServerId == row.ServerId &&
                x.AgentInstanceId == row.AgentInstanceId && x.Revision == row.BindingRevision && x.State == "active" && x.IsActive, ct);
        var storage = await db.StorageConfigs.AsNoTracking().Include(x => x.AccessKeySecret).Include(x => x.SecretKeySecret)
            .SingleOrDefaultAsync(x => x.Id == row.StorageConfigId && x.CompanyId == company && x.ProjectId == row.ProjectId, ct);
        var storageValid = storage is not null && (JsonSerializer.Deserialize<RemotePostgresStorageSnapshot>(row.StorageSnapshotJson)?.Matches(storage) ?? false);
        var admitted = valid && storageValid;
        var dispatch = false;
        if (row.State == "queued")
        {
            if (!admitted)
            {
                await db.RemotePostgresProtections.Where(x => x.Id == id && x.CompanyId == company && x.State == "queued" && x.Revision == row.Revision)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.CheckedAtUtc, DateTime.UtcNow).SetProperty(x => x.Revision, x => x.Revision + 1), ct);
                return;
            }
            // Storage preflight is a read before dispatch; failure cannot create a receiver.
            await store.ProbeAsync(row, ct);
            var changed = await db.RemotePostgresProtections.Where(x => x.Id == id && x.CompanyId == company && x.State == "queued" && x.Revision == row.Revision)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "dispatching").SetProperty(x => x.DispatchedAtUtc, DateTime.UtcNow)
                    .SetProperty(x => x.Revision, x => x.Revision + 1), ct);
            if (changed != 1) return;
            row = await db.RemotePostgresProtections.AsNoTracking().SingleAsync(x => x.Id == id && x.CompanyId == company, ct);
            dispatch = true;
        }
        RemotePostgresWalProof? proof = null;
        if (valid)
        {
            try { proof = await runner.ExecuteAsync(Target(row, source!, dispatch), !dispatch, ct); }
            catch (Exception ex) when (ex is not OutOfMemoryException && !ct.IsCancellationRequested)
            { Console.Error.WriteLine($"[remote-postgres-protection] id={id:D} observationFailure={ex.GetType().Name}"); }
        }
        var volume = "dunckops-pg-wal-" + id.ToString("N") + "-data";
        var matches = proof is not null && proof.ProtectionId == id && proof.ProvisionId == row.ProvisionId &&
            proof.SourceContainerId == row.SourceContainerId && proof.VolumeName == volume &&
            Regex.IsMatch(proof.RuntimeContainerId ?? "", @"\A[0-9a-f]{64}\z") && Regex.IsMatch(proof.SystemIdentifier ?? "", @"\A[0-9]{1,20}\z") &&
            proof.Timeline > 0 && proof.WalSegmentBytes is >= 1048576 and <= 67108864 &&
            (row.RuntimeContainerId is null || row.RuntimeContainerId == proof.RuntimeContainerId) &&
            (row.SystemIdentifier is null || row.SystemIdentifier == proof.SystemIdentifier && row.Timeline == proof.Timeline && row.WalSegmentBytes == proof.WalSegmentBytes);
        var state = matches && proof!.State is "collecting" or "stopped" ? proof.State : "reconciliation_required";
        if (row.State == "stop_requested" && state == "collecting") state = "stop_requested";
        if (row.RuntimeContainerId is not null && !matches) state = "verification_required";
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var updated = await db.RemotePostgresProtections.Where(x => x.Id == id && x.CompanyId == company && x.Revision == row.Revision)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, state).SetProperty(x => x.CheckedAtUtc, DateTime.UtcNow)
                    .SetProperty(x => x.Revision, x => x.Revision + 1)
                    .SetProperty(x => x.RuntimeContainerId, matches ? proof!.RuntimeContainerId : row.RuntimeContainerId)
                    .SetProperty(x => x.VolumeName, matches ? volume : row.VolumeName)
                    .SetProperty(x => x.SystemIdentifier, matches ? proof!.SystemIdentifier : row.SystemIdentifier)
                    .SetProperty(x => x.Timeline, matches ? proof!.Timeline : row.Timeline)
                    .SetProperty(x => x.WalSegmentBytes, matches ? proof!.WalSegmentBytes : row.WalSegmentBytes), ct);
            if (updated != 1) { await transaction.RollbackAsync(ct); return; }
            if (state != row.State)
            {
                db.AuditLogs.Add(new AuditLog { CompanyId = company, UserId = row.RequestedByUserId, EntityId = id,
                    EntityType = nameof(RemotePostgresProtection), Action = "server.postgresql.protection.observed",
                    Metadata = JsonSerializer.Serialize(new { row.ProvisionId, state }) });
                await db.SaveChangesAsync(ct);
            }
            await transaction.CommitAsync(ct);
        }
        if (!matches || !valid) return;
        row = await db.RemotePostgresProtections.AsNoTracking().SingleAsync(x => x.Id == id && x.CompanyId == company, ct);
        if (allowDispatch && admitted)
        {
            foreach (var segment in proof!.CompletedSegments.Take(64))
            {
                if (!Regex.IsMatch(segment, @"\A[0-9A-F]{24}\z") || !segment.StartsWith(row.Timeline!.Value.ToString("X8"))) continue;
                if (await db.RemotePostgresArchives.AsNoTracking().AnyAsync(x => x.ProtectionId == id && x.Kind == "wal" && x.NativeName == segment, ct)) continue;
                var binding = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{row.SystemIdentifier}/{row.Timeline}/{segment}")));
                db.RemotePostgresArchives.Add(RemotePostgresProtectionHandlers.NewArchive(row, "wal", segment, binding));
                await db.SaveChangesAsync(ct);
            }
        }
        // At most one publication/verification per cycle; receiver collection never implies PITR coverage.
        var artifact = await db.RemotePostgresArchives.AsNoTracking().Where(x => x.CompanyId == company && x.ProtectionId == id &&
            (allowDispatch ? x.State != "verified" : x.State != "queued"))
            .OrderBy(x => x.CheckedAtUtc ?? x.CreatedAt).FirstOrDefaultAsync(ct);
        if (artifact is not null && storageValid) await ProcessArchive(row, source!, artifact, allowDispatch && admitted, ct);
    }

    private RemotePostgresWalTarget Target(RemotePostgresProtection row, RemotePostgresProvision source, bool secret) =>
        new(new(new(row.CompanyId, row.ServerId, row.BindingId, row.AgentInstanceId, row.BindingRevision), source.Id,
            row.ProjectId, source.Name, row.Image, row.Major, secret ? encryption.Decrypt(source.EncryptedPassword) : ""),
            row.Id, row.SourceContainerId, row.SourcePort);

    private async Task ProcessArchive(RemotePostgresProtection row, RemotePostgresProvision source, RemotePostgresArchive artifact, bool allowDispatch, CancellationToken ct)
    {
        if (artifact.State == "uploading" && artifact.UploadLeaseUntilUtc > DateTime.UtcNow) return;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        operation.CancelAfter(TimeSpan.FromMinutes(20));
        ct = operation.Token;
        var publish = false;
        if (artifact.State == "queued")
        {
            if (!allowDispatch) return;
            var won = await db.RemotePostgresArchives.Where(x => x.Id == artifact.Id && x.CompanyId == row.CompanyId && x.Revision == artifact.Revision && x.State == "queued")
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "uploading").SetProperty(x => x.UploadLeaseUntilUtc, DateTime.UtcNow.AddMinutes(25))
                    .SetProperty(x => x.CheckedAtUtc, DateTime.UtcNow).SetProperty(x => x.Revision, x => x.Revision + 1), ct);
            if (won != 1) return;
            artifact = await db.RemotePostgresArchives.AsNoTracking().SingleAsync(x => x.Id == artifact.Id, ct); publish = true;
        }
        var verified = false;
        try
        {
            if (publish)
            {
                await store.PublishOnceAsync(row, artifact, (consume, token) => runner.ReadArchiveAsync(Target(row, source, false),
                    artifact.Id, artifact.BackupId, artifact.NativeName, artifact.BindingSha256, consume, token), async (digest, token) =>
                {
                    var changed = await db.RemotePostgresArchives.Where(x => x.Id == artifact.Id && x.CompanyId == row.CompanyId && x.State == "uploading" && x.Revision == artifact.Revision && x.UploadLeaseUntilUtc > DateTime.UtcNow)
                        .ExecuteUpdateAsync(s => s.SetProperty(x => x.PlainSha256, digest.PlainSha256).SetProperty(x => x.CipherSha256, digest.CipherSha256)
                            .SetProperty(x => x.PlainBytes, digest.PlainSizeBytes).SetProperty(x => x.CipherBytes, digest.CipherSizeBytes)
                            .SetProperty(x => x.Revision, x => x.Revision + 1), token);
                    if (changed != 1) throw new InvalidOperationException("Archive receipt fence changed.");
                    artifact = await db.RemotePostgresArchives.AsNoTracking().SingleAsync(x => x.Id == artifact.Id, token);
                }, ct);
            }
            verified = await store.VerifyAsync(row, artifact, ct);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && !ct.IsCancellationRequested)
        { Console.Error.WriteLine($"[remote-postgres-archive] id={artifact.Id:D} failureType={ex.GetType().Name}"); }
        var state = verified ? "verified" : artifact.VerifiedAtUtc is null ? "reconciliation_required" : "verification_required";
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var updated = await db.RemotePostgresArchives.Where(x => x.Id == artifact.Id && x.CompanyId == row.CompanyId && x.Revision == artifact.Revision)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, state).SetProperty(x => x.CheckedAtUtc, DateTime.UtcNow)
                .SetProperty(x => x.VerifiedAtUtc, verified ? DateTime.UtcNow : artifact.VerifiedAtUtc).SetProperty(x => x.Revision, x => x.Revision + 1), ct);
        if (updated == 1 && artifact.State != state)
        {
            db.AuditLogs.Add(new AuditLog { CompanyId = row.CompanyId, UserId = row.RequestedByUserId, EntityId = artifact.Id,
                EntityType = nameof(RemotePostgresArchive), Action = "server.postgresql.archive.observed", Metadata = JsonSerializer.Serialize(new { row.ProvisionId, state, artifact.Kind }) });
            await db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
        if (verified && artifact.Kind == "base_backup" && artifact.StartLsn is null && artifact.BackupId is not null)
            await CaptureWalRange(row, source, artifact, ct);
    }

    public async Task FenceUnstartedAsync(Guid companyId, Guid protectionId, CancellationToken ct)
    {
        var row = await db.RemotePostgresProtections.AsNoTracking().SingleAsync(x => x.Id == protectionId && x.CompanyId == companyId, ct);
        if (row.State == "failed") return;
        if (row.State != "reconciliation_required" || row.RuntimeContainerId is not null || row.VolumeName is not null)
            throw new DunckOps.Domain.Exceptions.BusinessException(DunckOps.Application.Common.Helpers.LocalizedText.Select(
                "Cercamento do coletor indisponível: a operação não está incerta ou já possui evidência. Preserve os recursos e reconcilie.",
                "Receiver fencing unavailable: the operation is not uncertain or already has evidence. Preserve resources and reconcile."),
                "remote_postgres.protection_fence_unavailable");
        var source = await db.RemotePostgresProvisions.AsNoTracking().SingleAsync(x => x.Id == row.ProvisionId && x.CompanyId == companyId, ct);
        var proof = await runner.FenceUnstartedAsync(Target(row, source, false), ct);
        if (proof is null || !proof.DispatchFenced || proof.ProtectionId != row.Id || string.IsNullOrWhiteSpace(proof.RuntimeContainerId))
            throw new DunckOps.Domain.Exceptions.BusinessException(DunckOps.Application.Common.Helpers.LocalizedText.Select(
                "O cercamento não foi comprovado. A reserva permanece incerta; não repita o despacho.",
                "Dispatch fencing was not proved. The reservation remains uncertain; do not dispatch again."),
                "remote_postgres.protection_fence_unavailable");
        await db.RemotePostgresProtections.Where(x => x.Id == row.Id && x.CompanyId == companyId && x.State == "reconciliation_required" && x.RuntimeContainerId == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "failed").SetProperty(x => x.RuntimeContainerId, proof.RuntimeContainerId)
                .SetProperty(x => x.CheckedAtUtc, DateTime.UtcNow).SetProperty(x => x.Revision, x => x.Revision + 1), ct);
    }

    public async Task RefreshMissingWalRangesAsync(CancellationToken ct)
    {
        var rows = await db.RemotePostgresArchives.AsNoTracking().Where(x => x.Kind == "base_backup" && x.State == "verified" && x.StartLsn == null && x.BackupId != null)
            .OrderBy(x => x.CheckedAtUtc ?? x.CreatedAt).Take(3).ToListAsync(ct);
        foreach (var artifact in rows)
        {
            var protection = await db.RemotePostgresProtections.AsNoTracking().SingleOrDefaultAsync(x => x.Id == artifact.ProtectionId && x.CompanyId == artifact.CompanyId, ct);
            var source = protection is null ? null : await db.RemotePostgresProvisions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == protection.ProvisionId && x.CompanyId == protection.CompanyId, ct);
            if (protection is null || source is null) continue;
            await CaptureWalRange(protection, source, artifact, ct);
        }
    }

    private async Task CaptureWalRange(RemotePostgresProtection row, RemotePostgresProvision source, RemotePostgresArchive artifact, CancellationToken ct)
    {
        try
        {
            var range = await runner.ReadWalRangeAsync(Target(row, source, false), artifact.BackupId!.Value, ct);
            if (range is null || !DunckOps.Domain.RemotePostgresWalCoverage.TryParseLsn(range.StartLsn, out _) ||
                !DunckOps.Domain.RemotePostgresWalCoverage.TryParseLsn(range.EndLsn, out _)) return;
            await db.RemotePostgresArchives.Where(x => x.Id == artifact.Id && x.CompanyId == row.CompanyId && x.StartLsn == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.StartLsn, range.StartLsn).SetProperty(x => x.EndLsn, range.EndLsn)
                    .SetProperty(x => x.Revision, x => x.Revision + 1), ct);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && !ct.IsCancellationRequested)
        { Console.Error.WriteLine($"[remote-postgres-wal-range] id={artifact.Id:D} failureType={ex.GetType().Name}"); }
    }
}
