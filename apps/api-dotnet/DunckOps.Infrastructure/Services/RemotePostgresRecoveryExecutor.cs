using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using DunckOps.Application.Commands.ControlPlane;
using DunckOps.Application.Interfaces;
using DunckOps.Domain;
using DunckOps.Domain.Entities;
using DunckOps.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace DunckOps.Infrastructure.Services;

public sealed class RemotePostgresRecoveryExecutor(
    ApplicationDbContext db, IEncryptionService encryption, IServerAgentTunnelClient tunnel,
    RemotePostgresArchiveStore store, RemotePostgresProtectionExecutor protection, IConfiguration cfg) : IRemotePostgresRecoveryReconciler
{
    private sealed record AgentProof(string State, string? TargetContainerId, int TargetPort, string? TargetVolumeName, string? ReplayLsn);

    public async Task PumpAsync(CancellationToken ct)
    {
        if (!bool.TryParse(cfg["REMOTE_POSTGRES_PROTECTION_ENABLED"], out var enabled) || !enabled) return;
        await protection.RefreshMissingWalRangesAsync(ct);
        var recovery = await db.RemotePostgresRecoveries.AsNoTracking().Where(x => x.State == "queued" || x.State == "dispatching" || x.State == "running" || x.State == "reconciliation_required")
            .OrderBy(x => x.CheckedAtUtc ?? x.CreatedAt).Select(x => new { x.CompanyId, x.Id }).FirstOrDefaultAsync(ct);
        if (recovery is not null) await InspectRecoveryAsync(recovery.CompanyId, recovery.Id, ct);
        var standby = await db.RemotePostgresStandbys.AsNoTracking().Where(x => x.State == "queued" || x.State == "dispatching" || x.State == "running" || x.State == "replaying" || x.State == "reconciliation_required")
            .OrderBy(x => x.CheckedAtUtc ?? x.CreatedAt).Select(x => new { x.CompanyId, x.Id }).FirstOrDefaultAsync(ct);
        if (standby is not null) await ObserveStandbyAsync(standby.CompanyId, standby.Id, false, ct);
        await ApplyRetentionAsync(ct);
    }

    public Task InspectRecoveryAsync(Guid companyId, Guid recoveryId, CancellationToken ct) => RunRecoveryAsync(companyId, recoveryId, ct);
    public Task PromoteAsync(Guid companyId, Guid standbyId, CancellationToken ct) => ObserveStandbyAsync(companyId, standbyId, true, ct);

    private async Task RunRecoveryAsync(Guid company, Guid id, CancellationToken ct)
    {
        var row = await db.RemotePostgresRecoveries.AsNoTracking().SingleAsync(x => x.Id == id && x.CompanyId == company, ct);
        if (row.State is "completed" or "failed" or "verification_required") return;
        var dispatch = false;
        if (row.State == "queued")
        {
            var won = await db.RemotePostgresRecoveries.Where(x => x.Id == id && x.CompanyId == company && x.State == "queued" && x.Revision == row.Revision)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "dispatching").SetProperty(x => x.DispatchedAtUtc, DateTime.UtcNow)
                    .SetProperty(x => x.Revision, x => x.Revision + 1), ct);
            if (won != 1) return;
            row = await db.RemotePostgresRecoveries.AsNoTracking().SingleAsync(x => x.Id == id, ct);
        }
        dispatch = row.State == "dispatching";
        AgentProof? proof = null;
        if (dispatch) proof = await DispatchAsync(row, "recovery", ct);
        else proof = await PostAsync<AgentProof>(row, "inspect", "recovery", false, ct);
        await PersistRecovery(row, proof, ct);
    }

    private async Task ObserveStandbyAsync(Guid company, Guid id, bool promote, CancellationToken ct)
    {
        var row = await db.RemotePostgresStandbys.AsNoTracking().SingleAsync(x => x.Id == id && x.CompanyId == company, ct);
        if (promote && row.State != "replaying") return;
        var dispatch = false;
        if (row.State == "queued")
        {
            var won = await db.RemotePostgresStandbys.Where(x => x.Id == id && x.CompanyId == company && x.State == "queued" && x.Revision == row.Revision)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "dispatching").SetProperty(x => x.DispatchedAtUtc, DateTime.UtcNow)
                    .SetProperty(x => x.Revision, x => x.Revision + 1), ct);
            if (won != 1) return;
            row = await db.RemotePostgresStandbys.AsNoTracking().SingleAsync(x => x.Id == id, ct);
        }
        dispatch = row.State == "dispatching";
        AgentProof? proof = null;
        if (promote) proof = await PostAsync<AgentProof>(ToRecovery(row), "promote", "standby", true, ct);
        else if (dispatch) proof = await DispatchAsync(ToRecovery(row), "standby", ct);
        else proof = await PostAsync<AgentProof>(ToRecovery(row), "inspect", "standby", true, ct);
        var state = proof?.State switch
        {
            "promoted" => "promoted",
            "replaying" or "running" => "replaying",
            _ => "reconciliation_required"
        };
        await db.RemotePostgresStandbys.Where(x => x.Id == row.Id && x.CompanyId == company && x.Revision == row.Revision)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, state).SetProperty(x => x.CheckedAtUtc, DateTime.UtcNow)
                .SetProperty(x => x.TargetContainerId, proof?.TargetContainerId ?? row.TargetContainerId)
                .SetProperty(x => x.TargetPort, proof?.TargetPort > 0 ? proof.TargetPort : row.TargetPort)
                .SetProperty(x => x.ReplayLsn, string.IsNullOrWhiteSpace(proof?.ReplayLsn) ? row.ReplayLsn : proof!.ReplayLsn)
                .SetProperty(x => x.CompletedAtUtc, state == "promoted" ? DateTime.UtcNow : row.CompletedAtUtc)
                .SetProperty(x => x.Revision, x => x.Revision + 1), ct);
    }

    private async Task<AgentProof?> DispatchAsync(RemotePostgresRecovery row, string mode, CancellationToken ct)
    {
        var prepared = await PostAsync<AgentProof>(row, "prepare", mode, false, ct);
        if (prepared?.State != "prepared") return null;
        var protection = await db.RemotePostgresProtections.AsNoTracking().SingleAsync(x => x.Id == row.ProtectionId, ct);
        var archives = await db.RemotePostgresArchives.AsNoTracking().Where(x => x.ProtectionId == row.ProtectionId && x.State == "verified").ToListAsync(ct);
        var basis = archives.Single(x => x.Id == row.ArchiveId);
        var directory = Path.Combine(Path.GetTempPath(), "dunckops-pg-recovery-" + row.Id.ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var basePath = Path.Combine(directory, "base.tar");
            await store.MaterializeVerifiedAsync(protection, basis, basePath, ct);
            if (!await StageAsync(row, mode, "base", basePath, ct)) return null;
            if (row.RecoveryTargetLsn is not null && RemotePostgresWalCoverage.TryParseLsn(basis.EndLsn, out var end) &&
                RemotePostgresWalCoverage.TryParseLsn(row.RecoveryTargetLsn, out var target) && target > end)
            {
                var needed = RemotePostgresWalCoverage.SegmentContaining(target, (uint)protection.Timeline!.Value, protection.WalSegmentBytes!.Value);
                var start = RemotePostgresWalCoverage.SegmentContaining(end, (uint)protection.Timeline.Value, protection.WalSegmentBytes.Value);
                var staged = 0;
                foreach (var wal in archives.Where(x => x.Kind == "wal"))
                {
                    if (!RemotePostgresWalCoverage.TryParseSegment(wal.NativeName, protection.WalSegmentBytes.Value, out var segment)) continue;
                    if (segment.Index < start.Index || segment.Index > needed.Index) continue;
                    var path = Path.Combine(directory, segment.Name);
                    await store.MaterializeVerifiedAsync(protection, wal, path, ct);
                    if (!await StageAsync(row, mode, "wal", path, ct)) return null;
                    staged++;
                }
                if ((ulong)staged < needed.Index - start.Index + 1) return null;
            }
            return await PostAsync<AgentProof>(row, "start", mode, true, ct);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"[remote-postgres-recovery] id={row.Id:D} failureType={ex.GetType().Name}");
            return null;
        }
        finally
        {
            try { Directory.Delete(directory, true); } catch (IOException) { }
        }
    }

    public async Task ApplyRetentionAsync(CancellationToken ct)
    {
        var policies = await db.RemotePostgresRetentionPolicies.AsNoTracking().Where(x => x.Enabled).Take(5).ToListAsync(ct);
        foreach (var policy in policies)
        {
            var protectionIds = await db.RemotePostgresProtections.AsNoTracking()
                .Where(x => x.CompanyId == policy.CompanyId && x.ProvisionId == policy.ProvisionId).Select(x => x.Id).ToListAsync(ct);
            var bases = await db.RemotePostgresArchives.AsNoTracking().Where(x => x.CompanyId == policy.CompanyId && protectionIds.Contains(x.ProtectionId) &&
                x.Kind == "base_backup" && x.State == "verified" && x.StartLsn != null).OrderByDescending(x => x.VerifiedAtUtc).ToListAsync(ct);
            var retained = bases.Take(Math.Max(1, policy.KeepVerifiedBases)).Select(x => x.Id).ToHashSet();
            var referenced = (await db.RemotePostgresRecoveries.AsNoTracking().Where(x => x.CompanyId == policy.CompanyId && x.ProvisionId == policy.ProvisionId)
                .Select(x => x.ArchiveId).ToListAsync(ct)).Concat(await db.RemotePostgresStandbys.AsNoTracking()
                .Where(x => x.CompanyId == policy.CompanyId && x.ProvisionId == policy.ProvisionId).Select(x => x.ArchiveId).ToListAsync(ct)).ToHashSet();
            var pending = await db.RemotePostgresRetentionActions.AsNoTracking().Where(x => x.CompanyId == policy.CompanyId && x.ProvisionId == policy.ProvisionId && x.State == "queued")
                .Select(x => x.ArchiveId).ToListAsync(ct);
            foreach (var archiveId in pending)
            {
                var existing = bases.FirstOrDefault(x => x.Id == archiveId) ?? await db.RemotePostgresArchives.AsNoTracking().SingleOrDefaultAsync(x => x.Id == archiveId, ct);
                if (existing is not null) await DeleteEligible(policy, existing, ct);
            }
            foreach (var archive in bases.Where(x => !retained.Contains(x.Id) && !referenced.Contains(x.Id)).Take(1))
                await DeleteEligible(policy, archive, ct);
        }
    }

    private async Task DeleteEligible(RemotePostgresRetentionPolicy policy, RemotePostgresArchive archive, CancellationToken ct)
    {
        var existing = await db.RemotePostgresRetentionActions.AsNoTracking()
            .SingleOrDefaultAsync(x => x.CompanyId == policy.CompanyId && x.ArchiveId == archive.Id && x.State != "deleted", ct);
        if (existing is { State: not "queued" }) return;
        var actionId = existing?.Id ?? Guid.NewGuid();
        if (existing is null)
        {
            db.RemotePostgresRetentionActions.Add(new RemotePostgresRetentionAction
            {
                Id = actionId, CompanyId = policy.CompanyId, ProvisionId = policy.ProvisionId, ProtectionId = archive.ProtectionId,
                ArchiveId = archive.Id, Revision = 1
            });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) { return; }
        }
        var won = await db.RemotePostgresRetentionActions.Where(x => x.Id == actionId && x.State == "queued")
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "dispatching").SetProperty(x => x.DispatchedAtUtc, DateTime.UtcNow)
                .SetProperty(x => x.Revision, x => x.Revision + 1), ct);
        if (won != 1) return;
        var protection = await db.RemotePostgresProtections.AsNoTracking().SingleAsync(x => x.Id == archive.ProtectionId, ct);
        var result = await store.DeleteOnceAsync(protection, archive, ct);
        var state = result is "deleted" or "deletion_blocked" or "reconciliation_required" ? result : "reconciliation_required";
        await db.RemotePostgresRetentionActions.Where(x => x.Id == actionId && x.State == "dispatching")
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, state).SetProperty(x => x.ResultCode, result)
                .SetProperty(x => x.CheckedAtUtc, DateTime.UtcNow).SetProperty(x => x.Revision, x => x.Revision + 1), ct);
    }

    private async Task PersistRecovery(RemotePostgresRecovery row, AgentProof? proof, CancellationToken ct)
    {
        var state = proof?.State == "completed" && proof.TargetPort > 0 && !string.IsNullOrWhiteSpace(proof.ReplayLsn) ? "completed"
            : proof?.State is "running" or "replaying" ? "running" : "reconciliation_required";
        await db.RemotePostgresRecoveries.Where(x => x.Id == row.Id && x.CompanyId == row.CompanyId && x.Revision == row.Revision)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, state).SetProperty(x => x.CheckedAtUtc, DateTime.UtcNow)
                .SetProperty(x => x.CompletedAtUtc, state == "completed" ? DateTime.UtcNow : row.CompletedAtUtc)
                .SetProperty(x => x.TargetContainerId, proof?.TargetContainerId ?? row.TargetContainerId)
                .SetProperty(x => x.TargetPort, proof?.TargetPort > 0 ? proof.TargetPort : row.TargetPort)
                .SetProperty(x => x.TargetVolumeName, proof?.TargetVolumeName ?? row.TargetVolumeName)
                .SetProperty(x => x.ReplayLsn, string.IsNullOrWhiteSpace(proof?.ReplayLsn) ? row.ReplayLsn : proof!.ReplayLsn)
                .SetProperty(x => x.Revision, x => x.Revision + 1), ct);
    }

    private static RemotePostgresRecovery ToRecovery(RemotePostgresStandby row) => new()
    {
        Id = row.Id, CompanyId = row.CompanyId, ProjectId = row.ProjectId, ServerId = row.ServerId, ProvisionId = row.ProvisionId,
        ProtectionId = row.ProtectionId, BackupId = row.BackupId, ArchiveId = row.ArchiveId, BindingId = row.BindingId,
        AgentInstanceId = row.AgentInstanceId, BindingRevision = row.BindingRevision, TargetName = row.TargetName, Image = row.Image,
        Major = row.Major, EncryptedPassword = row.EncryptedPassword
    };

    private async Task<bool> StageAsync(RemotePostgresRecovery row, string mode, string kind, string path, CancellationToken ct)
    {
        var staged = false;
        await tunnel.ExecuteAsync(Target(row).Agent, TimeSpan.FromMinutes(10), async (http, token) =>
        {
            await using var stream = File.OpenRead(path);
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/remote-postgres/recoveries/stage") { Content = new StreamContent(stream) };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            request.Headers.Add("X-Recovery-Id", row.Id.ToString("D"));
            request.Headers.Add("X-Recovery-Mode", mode);
            request.Headers.Add("X-Recovery-Kind", kind);
            using var response = await http.SendAsync(request, token);
            staged = response.IsSuccessStatusCode;
            return true;
        }, ct);
        return staged;
    }

    private Task<T?> PostAsync<T>(RemotePostgresRecovery row, string action, string mode, bool includeNewPassword, CancellationToken ct) =>
        tunnel.ExecuteAsync<T?>(Target(row).Agent, action is "start" or "prepare" ? TimeSpan.FromMinutes(10) : TimeSpan.FromMinutes(3), async (http, token) =>
        {
            var source = await db.RemotePostgresProvisions.AsNoTracking().SingleAsync(x => x.Id == row.ProvisionId, token);
            var archive = await db.RemotePostgresArchives.AsNoTracking().SingleAsync(x => x.Id == row.ArchiveId, token);
            var body = new
            {
                recoveryId = row.Id, protectionId = row.ProtectionId, backupId = row.BackupId, archiveId = row.ArchiveId,
                targetName = row.TargetName, recoveryTargetLsn = row.RecoveryTargetLsn, mode,
                expectedManifestSha256 = archive.BindingSha256,
                source = new
                {
                    companyId = row.CompanyId, serverId = row.ServerId, bindingId = row.BindingId, agentInstanceId = row.AgentInstanceId,
                    operationId = row.ProvisionId, projectId = row.ProjectId, name = source.Name, image = row.Image, major = row.Major,
                    password = action == "start" ? encryption.Decrypt(source.EncryptedPassword) : ""
                },
                newPassword = includeNewPassword || action is "start" or "inspect" or "promote" ? encryption.Decrypt(row.EncryptedPassword) : ""
            };
            using var response = await http.PostAsJsonAsync("api/remote-postgres/recoveries/" + action, body, token);
            if (!response.IsSuccessStatusCode) return default;
            return await response.Content.ReadFromJsonAsync<T>(token);
        }, ct);

    private static RemotePostgresTarget Target(RemotePostgresRecovery row) =>
        new(new(row.CompanyId, row.ServerId, row.BindingId, row.AgentInstanceId, row.BindingRevision), row.ProvisionId, row.ProjectId, row.TargetName, row.Image, row.Major, "");
}
