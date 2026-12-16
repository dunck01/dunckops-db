using System;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Commands.ControlPlane;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace DunckOps.Infrastructure.Services;

public sealed class RemotePostgresRestoreExecutor(
    ApplicationDbContext db,
    IEncryptionService encryption,
    IRemotePostgresRestoreRunner runner,
    IConfiguration cfg) : IRemotePostgresRestoreReconciler
{
    public async Task PumpAsync(CancellationToken ct)
    {
        if (!bool.TryParse(cfg["REMOTE_POSTGRES_BACKUPS_ENABLED"], out var enabled) || !enabled) return;
        var ids = await db.RemotePostgresRestores.AsNoTracking()
            .Where(x => x.State == "queued" || x.State == "dispatching" || x.State == "running")
            .OrderBy(x => x.CheckedAtUtc ?? x.CreatedAt).Take(10).Select(x => new { x.Id, x.CompanyId }).ToListAsync(ct);

        foreach (var row in ids)
        {
            await ProcessAsync(row.CompanyId, row.Id, true, ct);
        }
    }

    public Task<RemotePostgresRestoreDto> InspectAsync(Guid companyId, Guid restoreId, CancellationToken ct) =>
        ProcessAsync(companyId, restoreId, false, ct);

    private async Task<RemotePostgresRestoreDto> ProcessAsync(Guid company, Guid id, bool allowDispatch, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("Remote restore dispatch requires autocommit fencing.");

        var row = await db.RemotePostgresRestores.AsNoTracking().SingleAsync(x => x.Id == id && x.CompanyId == company, ct);
        if ((row.State == "queued" || row.State == "dispatching") && !allowDispatch)
            return RemotePostgresRestoreHandlers.Dto(row);

        var source = await db.RemotePostgresProvisions.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == row.SourceProvisionId && x.CompanyId == company && x.IsActive, ct);

        var backup = await db.RemotePostgresBackups.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == row.BackupId && x.CompanyId == company && x.ProvisionId == row.SourceProvisionId, ct);

        var valid = source is not null && source.CataloguedAtUtc is not null && source.ProjectId == row.ProjectId &&
            source.ServerId == row.ServerId && source.BindingId == row.BindingId && source.AgentInstanceId == row.AgentInstanceId &&
            source.BindingRevision == row.BindingRevision && source.Image == row.Image && source.Major == row.Major &&
            backup is not null && backup.State == "completed" && !string.IsNullOrEmpty(backup.ManifestSha256) &&
            !string.IsNullOrEmpty(backup.VolumeName) && backup.SizeBytes is > 0 &&
            await db.Projects.AsNoTracking().AnyAsync(x => x.Id == row.ProjectId && x.CompanyId == company && x.IsActive, ct) &&
            await db.ServerAgentBindings.AsNoTracking().AnyAsync(x => x.Id == row.BindingId && x.CompanyId == company && x.ServerId == row.ServerId &&
                x.AgentInstanceId == row.AgentInstanceId && x.Revision == row.BindingRevision && x.State == "active" && x.IsActive, ct);

        var expectedFixtureCount = backup?.FixtureRowCount;
        var expectedFixtureMd5 = backup?.FixtureChecksumMd5;
        var hasReference = expectedFixtureCount is > 0 &&
            Regex.IsMatch(expectedFixtureMd5 ?? "", @"\A[0-9a-f]{32}\z") &&
            backup?.FixtureCapturedAtUtc is not null && backup.DispatchedAtUtc is not null &&
            backup.FixtureCapturedAtUtc <= backup.DispatchedAtUtc;
        var dispatch = false;
        if (row.State == "queued")
        {
            if (!valid || !hasReference || source!.State != "ready")
            {
                await db.RemotePostgresRestores.Where(x => x.Id == id && x.CompanyId == company && x.State == "queued" && x.Revision == row.Revision)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.CheckedAtUtc, DateTime.UtcNow).SetProperty(x => x.Revision, x => x.Revision + 1), ct);
                return RemotePostgresRestoreHandlers.Dto(await Reload(company, id, ct));
            }

            var changed = await db.RemotePostgresRestores.Where(x => x.Id == id && x.CompanyId == company && x.State == "queued" && x.Revision == row.Revision)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "dispatching").SetProperty(x => x.DispatchedAtUtc, DateTime.UtcNow)
                    .SetProperty(x => x.Revision, x => x.Revision + 1), ct);

            if (changed != 1) return RemotePostgresRestoreHandlers.Dto(await Reload(company, id, ct));
            row = await Reload(company, id, ct);
            dispatch = true;
        }

        RemotePostgresRestoreProof? proof = null;

        if (valid && hasReference)
        {
            try
            {
                var target = new RemotePostgresTarget(new(company, row.ServerId, row.BindingId, row.AgentInstanceId, row.BindingRevision),
                    source!.Id, row.ProjectId, source.Name, row.Image, row.Major, dispatch ? encryption.Decrypt(source.EncryptedPassword) : "");
                var newPassword = encryption.Decrypt(row.EncryptedPassword);
                proof = await runner.ExecuteAsync(new(target, id, row.BackupId, row.TargetName, newPassword, backup!.ManifestSha256!,
                    expectedFixtureCount, expectedFixtureMd5), !dispatch, ct);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Console.Error.WriteLine($"[remote-postgres-restore] restore={id:D} failureType={ex.GetType().Name}");
            }
        }

        var state = "reconciliation_required";
        var volume = "dunckops-pg-restore-" + id.ToString("N") + "-data";
        var matches = proof is not null && proof.RestoreId == id && proof.ProvisionId == row.SourceProvisionId &&
            proof.BackupId == row.BackupId && proof.TargetName == row.TargetName &&
            proof.TargetVolumeName == volume &&
            Regex.IsMatch(proof.TargetContainerId ?? "", @"\A[0-9a-fA-F]{64}\z") &&
            (row.TargetContainerId is null || row.TargetContainerId == proof.TargetContainerId);

        if (matches && proof!.State is "running" or "failed") state = proof.State;

        // Verify that restored manifest strictly matches selected backup's persisted manifest
        var manifestMatchesBackup = matches && proof!.State == "completed" &&
            string.Equals(proof.VerifiedManifestSha256, backup?.ManifestSha256, StringComparison.OrdinalIgnoreCase);

        // Verify comparison proof against reference fixture captured prior to backup
        var comparisonValid = false;
        if (manifestMatchesBackup && !string.IsNullOrWhiteSpace(proof!.ComparisonProof))
        {
            try
            {
                using var proofDoc = JsonDocument.Parse(proof.ComparisonProof);
                var root = proofDoc.RootElement;
                var match = root.TryGetProperty("match", out var mProp) && mProp.GetBoolean();
                var restoredCount = root.TryGetProperty("restoredRowCount", out var cProp) ? cProp.GetInt32() : 0;
                var restoredMd5 = root.TryGetProperty("restoredChecksumMd5", out var mdProp) ? mdProp.GetString() : null;

                var countOk = hasReference && restoredCount == expectedFixtureCount;
                var md5Ok = hasReference && string.Equals(restoredMd5, expectedFixtureMd5, StringComparison.OrdinalIgnoreCase);

                comparisonValid = match && countOk && md5Ok && !string.IsNullOrEmpty(restoredMd5);
            }
            catch
            {
                comparisonValid = false;
            }
        }

        if (manifestMatchesBackup && comparisonValid &&
            Regex.IsMatch(proof!.VerifiedManifestSha256 ?? "", @"\A[0-9a-fA-F]{64}\z") &&
            proof.RestoredBytes is > 0 && proof.RestoredFileCount is > 0 && proof.TargetPort is > 0 and <= 65535 &&
            (row.VerifiedManifestSha256 is null ||
             (row.VerifiedManifestSha256 == proof.VerifiedManifestSha256 &&
              row.RestoredBytes == proof.RestoredBytes &&
              row.RestoredFileCount == proof.RestoredFileCount)))
        {
            state = "completed";
        }

        if (row.VerifiedManifestSha256 is not null && state != "completed") state = "verification_required";

        using var persist = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var checkedAt = DateTime.UtcNow;
        var completedAt = row.CompletedAtUtc ?? (state is "completed" or "failed" ? checkedAt : (DateTime?)null);

        await using var observation = await db.Database.BeginTransactionAsync(persist.Token);
        var updated = await db.RemotePostgresRestores.Where(x => x.Id == id && x.CompanyId == company && x.Revision == row.Revision)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, state).SetProperty(x => x.CheckedAtUtc, checkedAt)
                .SetProperty(x => x.CompletedAtUtc, completedAt).SetProperty(x => x.Revision, x => x.Revision + 1)
                .SetProperty(x => x.TargetContainerId, matches ? proof!.TargetContainerId : row.TargetContainerId)
                .SetProperty(x => x.TargetPort, matches ? proof!.TargetPort : row.TargetPort)
                .SetProperty(x => x.TargetVolumeName, matches ? volume : row.TargetVolumeName)
                .SetProperty(x => x.VerifiedManifestSha256, state == "completed" ? proof!.VerifiedManifestSha256 : row.VerifiedManifestSha256)
                .SetProperty(x => x.RestoredBytes, state == "completed" ? proof!.RestoredBytes : row.RestoredBytes)
                .SetProperty(x => x.RestoredFileCount, state == "completed" ? proof!.RestoredFileCount : row.RestoredFileCount)
                .SetProperty(x => x.ComparisonProof, state == "completed" ? proof!.ComparisonProof : row.ComparisonProof), persist.Token);

        if (updated == 1 && state != row.State)
        {
            db.AuditLogs.Add(new AuditLog
            {
                CompanyId = company,
                UserId = row.RequestedByUserId,
                EntityType = "RemotePostgresRestore",
                EntityId = id,
                Action = "server.postgresql.restore.observed",
                Metadata = JsonSerializer.Serialize(new { row.SourceProvisionId, row.ServerId, state })
            });
            await db.SaveChangesAsync(persist.Token);
        }

        await observation.CommitAsync(persist.Token);
        return RemotePostgresRestoreHandlers.Dto(await Reload(company, id, persist.Token));
    }

    private Task<RemotePostgresRestore> Reload(Guid company, Guid id, CancellationToken ct) =>
        db.RemotePostgresRestores.AsNoTracking().SingleAsync(x => x.Id == id && x.CompanyId == company, ct);
}
