using System.Text.Json;
using System.Text.RegularExpressions;
using DunckOps.Application.Commands.ControlPlane;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace DunckOps.Infrastructure.Services;

public sealed class RemotePostgresBackupExecutor(ApplicationDbContext db, IEncryptionService encryption,
    IRemotePostgresBackupRunner runner, IRemotePostgresSeeder seeder, IConfiguration cfg) : IRemotePostgresBackupReconciler
{
    public async Task PumpAsync(CancellationToken ct)
    {
        if (!bool.TryParse(cfg["REMOTE_POSTGRES_BACKUPS_ENABLED"], out var enabled) || !enabled) return;
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO remote_postgres_backup_worker_heartbeat (\"Id\", \"SeenAtUtc\") VALUES (1, {DateTime.UtcNow}) ON CONFLICT (\"Id\") DO UPDATE SET \"SeenAtUtc\" = EXCLUDED.\"SeenAtUtc\"", ct);
        var ids = await db.RemotePostgresBackups.AsNoTracking().Where(x => x.State == "queued" || x.State == "dispatching" || x.State == "running")
            .OrderBy(x => x.CheckedAtUtc ?? x.CreatedAt).Take(10).Select(x => new { x.Id, x.CompanyId }).ToListAsync(ct);
        foreach (var row in ids)
        {
            await db.RemotePostgresBackupWorkerHeartbeats.Where(x => x.Id == 1).ExecuteUpdateAsync(s => s.SetProperty(x => x.SeenAtUtc, DateTime.UtcNow), ct);
            await ProcessAsync(row.CompanyId, row.Id, true, ct);
        }
    }

    public Task<RemotePostgresBackupDto> InspectAsync(Guid companyId, Guid backupId, CancellationToken ct) => ProcessAsync(companyId, backupId, false, ct);

    public async Task<RemotePostgresBackupDto> FenceUnstartedAsync(Guid companyId, Guid backupId, CancellationToken ct)
    {
        var row = await Reload(companyId, backupId, ct);
        if (row.State == "failed") return await InspectAsync(companyId, backupId, ct);
        return await ProcessAsync(companyId, backupId, false, ct, fenceUnstarted: true);
    }

    private async Task<RemotePostgresBackupDto> ProcessAsync(Guid company, Guid id, bool allowDispatch, CancellationToken ct, bool fenceUnstarted = false)
    {
        if (db.Database.CurrentTransaction is not null) throw new InvalidOperationException("Remote backup dispatch requires autocommit fencing.");
        var row = await db.RemotePostgresBackups.AsNoTracking().SingleAsync(x => x.Id == id && x.CompanyId == company, ct);
        if (fenceUnstarted && (row.State != "reconciliation_required" || row.RuntimeContainerId is not null || row.ManifestSha256 is not null))
            throw new DunckOps.Domain.Exceptions.BusinessException(LocalizedText.Select(
                "Cercamento indisponível: a operação não está incerta ou já possui evidência de execução. Preserve os recursos e reconcilie sem reexecutar.",
                "Dispatch fencing unavailable: the operation is not uncertain or already has execution evidence. Preserve resources and reconcile without re-executing."),
                "remote_postgres.backup_fence_unavailable");
        if (row.State == "queued" && !allowDispatch) return RemotePostgresBackupHandlers.Dto(row);
        var source = await db.RemotePostgresProvisions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == row.ProvisionId && x.CompanyId == company && x.IsActive, ct);
        var valid = source is not null && source.CataloguedAtUtc is not null && source.ProjectId == row.ProjectId && source.ServerId == row.ServerId &&
            source.BindingId == row.BindingId && source.AgentInstanceId == row.AgentInstanceId && source.BindingRevision == row.BindingRevision &&
            source.ContainerId == row.SourceContainerId && source.Port == row.SourcePort && source.Image == row.Image && source.Major == row.Major &&
            await db.Projects.AsNoTracking().AnyAsync(x => x.Id == row.ProjectId && x.CompanyId == company && x.IsActive, ct) &&
            await db.ServerAgentBindings.AsNoTracking().AnyAsync(x => x.Id == row.BindingId && x.CompanyId == company && x.ServerId == row.ServerId &&
                x.AgentInstanceId == row.AgentInstanceId && x.Revision == row.BindingRevision && x.State == "active" && x.IsActive, ct);
        var dispatch = false;
        if (row.State == "queued")
        {
            if (!valid || source!.State != "ready")
            {
                // Blocked tenants/sources must not starve other queued work in the bounded scanner batch.
                await db.RemotePostgresBackups.Where(x => x.Id == id && x.CompanyId == company && x.State == "queued" && x.Revision == row.Revision)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.CheckedAtUtc, DateTime.UtcNow).SetProperty(x => x.Revision, x => x.Revision + 1), ct);
                return RemotePostgresBackupHandlers.Dto(await Reload(company, id, ct));
            }
            // Read-only capture precedes the durable dispatch fence. Losing callers cannot overwrite it.
            // Missing fixture does not prevent a physical backup, but that backup cannot prove a fixture restore.
            RemotePostgresSeedResult? fixture = null;
            try
            {
                var referenceTarget = new RemotePostgresTarget(new(company, row.ServerId, row.BindingId, row.AgentInstanceId, row.BindingRevision),
                    source!.Id, row.ProjectId, source.Name, row.Image, row.Major, encryption.Decrypt(source.EncryptedPassword));
                fixture = await seeder.InspectFixtureAsync(referenceTarget, ct);
                if (fixture is not null && (fixture.RowCount <= 0 || !Regex.IsMatch(fixture.ChecksumMd5 ?? "", @"\A[0-9a-f]{32}\z"))) fixture = null;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException && ex is not OperationCanceledException)
            {
                Console.Error.WriteLine($"[remote-postgres-backup] backup={id:D} referenceFailureType={ex.GetType().Name}");
            }
            var fixtureCapturedAt = fixture is null ? (DateTime?)null : DateTime.UtcNow;
            var fixtureCount = fixture?.RowCount;
            var fixtureMd5 = fixture?.ChecksumMd5;
            var changed = await db.RemotePostgresBackups.Where(x => x.Id == id && x.CompanyId == company && x.State == "queued" && x.Revision == row.Revision)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "dispatching").SetProperty(x => x.DispatchedAtUtc, DateTime.UtcNow)
                    .SetProperty(x => x.FixtureRowCount, fixtureCount).SetProperty(x => x.FixtureChecksumMd5, fixtureMd5)
                    .SetProperty(x => x.FixtureCapturedAtUtc, fixtureCapturedAt)
                    .SetProperty(x => x.Revision, x => x.Revision + 1), ct);
            if (changed != 1) return RemotePostgresBackupHandlers.Dto(await Reload(company, id, ct));
            row = await Reload(company, id, ct);
            dispatch = true; // Exactly this CAS winner may start. Every later worker/API call is inspection-only.
        }
        RemotePostgresBackupProof? proof = null;
        if (valid)
        {
            try
            {
                var target = new RemotePostgresTarget(new(company, row.ServerId, row.BindingId, row.AgentInstanceId, row.BindingRevision),
                    source!.Id, row.ProjectId, source.Name, row.Image, row.Major, dispatch ? encryption.Decrypt(source.EncryptedPassword) : "");
                var request = new RemotePostgresBackupTarget(target, id, row.SourceContainerId, row.SourcePort);
                proof = fenceUnstarted
                    ? await runner.FenceUnstartedAsync(request, ct)
                    : await runner.ExecuteAsync(request, !dispatch, ct);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Console.Error.WriteLine($"[remote-postgres-backup] backup={id:D} failureType={ex.GetType().Name}");
            }
        }
        var state = "reconciliation_required";
        var volume = "dunckops-pg-backup-" + id.ToString("N") + "-data";
        var matches = proof is not null && proof.BackupId == id && proof.ProvisionId == row.ProvisionId &&
            proof.SourceContainerId == row.SourceContainerId && proof.VolumeName == volume &&
            Regex.IsMatch(proof.RuntimeContainerId ?? "", @"\A[0-9a-f]{64}\z") &&
            (!proof.DispatchFenced || proof.State == "failed" && row.ManifestSha256 is null && proof.ManifestSha256 is null) &&
            (row.RuntimeContainerId is null || row.RuntimeContainerId == proof.RuntimeContainerId);
        if (matches && proof!.State is "running" or "failed") state = proof.State;
        if (matches && !proof!.DispatchFenced && proof.State == "completed" && Regex.IsMatch(proof.ManifestSha256 ?? "", @"\A[0-9a-f]{64}\z") &&
            proof.SizeBytes is > 0 && proof.FileCount is > 0 &&
            (row.ManifestSha256 is null || row.ManifestSha256 == proof.ManifestSha256 && row.SizeBytes == proof.SizeBytes && row.FileCount == proof.FileCount)) state = "completed";
        // Terminal success is never replaced by an unproved running/failed response after resource tampering.
        if (row.ManifestSha256 is not null && state != "completed") state = "verification_required";
        using var persist = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var checkedAt = DateTime.UtcNow;
        var completedAt = row.CompletedAtUtc ?? (state is "completed" or "failed" ? checkedAt : (DateTime?)null);
        await using var observation = await db.Database.BeginTransactionAsync(persist.Token);
        var updated = await db.RemotePostgresBackups.Where(x => x.Id == id && x.CompanyId == company && x.Revision == row.Revision)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, state).SetProperty(x => x.CheckedAtUtc, checkedAt)
                .SetProperty(x => x.CompletedAtUtc, completedAt).SetProperty(x => x.Revision, x => x.Revision + 1)
                .SetProperty(x => x.RuntimeContainerId, matches ? proof!.RuntimeContainerId : row.RuntimeContainerId)
                .SetProperty(x => x.VolumeName, matches && !proof!.DispatchFenced ? volume : row.VolumeName)
                .SetProperty(x => x.ManifestSha256, state == "completed" ? proof!.ManifestSha256 : row.ManifestSha256)
                .SetProperty(x => x.SizeBytes, state == "completed" ? proof!.SizeBytes : row.SizeBytes)
                .SetProperty(x => x.FileCount, state == "completed" ? proof!.FileCount : row.FileCount), persist.Token);
        if (updated == 1 && state != row.State)
        {
            db.AuditLogs.Add(new AuditLog { CompanyId = company, UserId = row.RequestedByUserId, EntityType = "RemotePostgresBackup", EntityId = id,
                Action = "server.postgresql.backup.observed", Metadata = JsonSerializer.Serialize(new { row.ProvisionId, row.ServerId, state, dispatchFenced = proof?.DispatchFenced ?? false }) });
            await db.SaveChangesAsync(persist.Token);
        }
        await observation.CommitAsync(persist.Token);
        return RemotePostgresBackupHandlers.Dto(await Reload(company, id, persist.Token));
    }
    private Task<RemotePostgresBackup> Reload(Guid company, Guid id, CancellationToken ct) => db.RemotePostgresBackups.AsNoTracking()
        .SingleAsync(x => x.Id == id && x.CompanyId == company, ct);
}
