using System.Text.Json;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Services;

// Records the bounded native restore check, not production readiness or PITR coverage.
public static class EngineRestoreValidationRecorder
{
    public static async Task RecordAsync(IEngineDbContext context, Guid companyId, Guid sourceId,
        string engine, string operation, EngineOperationResponse response, CancellationToken ct)
    {
        if (operation != "verify-restore" || engine is not ("mysql" or "mariadb" or "mongodb" or "cassandra") ||
            response.StatusCode is < 200 or >= 300 || response.Result.Operation != operation || response.Result.Engine != engine ||
            response.Result.State != (engine is "mongodb" or "cassandra" ? "completed" : "validated")) return;
        var details = response.Result.Details;
        if (details.ValueKind != JsonValueKind.Object ||
            details.TryGetProperty("completionUnknown", out var unknown) && unknown.ValueKind == JsonValueKind.True ||
            !details.TryGetProperty("snapshotId", out var reference) || !reference.TryGetGuid(out var snapshotId) ||
            !details.TryGetProperty(engine is "mongodb" or "cassandra" ? "snapshotManifestSha256" : "manifestSha256", out var hash) ||
            hash.ValueKind != JsonValueKind.String) throw new InvalidOperationException("engine_job.validation_identity_invalid");

        var manifestSha256 = hash.GetString();
        var snapshot = await context.EngineSnapshots.AsNoTracking().SingleOrDefaultAsync(s => s.CompanyId == companyId &&
            s.SourceId == sourceId && s.Engine == engine && s.SnapshotId == snapshotId && s.ManifestSha256 == manifestSha256 &&
            s.State != "deleting" && s.State != "deleted", ct)
            ?? throw new InvalidOperationException("engine_job.validation_snapshot_mismatch");
        var changed = await context.EngineSnapshots.Where(s => s.Id == snapshot.Id && s.CompanyId == companyId &&
                s.ManifestSha256 == snapshot.ManifestSha256 && s.State != "deleting" && s.State != "deleted")
            .ExecuteUpdateAsync(setters => setters.SetProperty(s => s.RestoreValidated, true), ct);
        if (changed != 1) throw new InvalidOperationException("engine_job.validation_snapshot_changed");
        var metadata = JsonSerializer.Serialize(new { operationId = response.Result.OperationId, snapshotId,
            manifestSha256 = snapshot.ManifestSha256, engine, scope = "native-restore-checks", productionReady = false });
        // The execution proof is already validated by the engine runner. Keep only public identities here.
        context.AuditLogs.Add(new AuditLog { CompanyId = companyId, Action = "engine_snapshot.restore_checked",
            EntityType = "EngineSnapshot", EntityId = snapshot.Id, Metadata = metadata });
        await context.SaveChangesAsync(ct);
    }
}
