using DunckOps.Domain.Entities;
using DunckOps.Application.Common.Helpers;
using DunckOps.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Infrastructure.Services;

// Shares the caller's scoped DbContext and SaveChanges. No source SQL, new jobs,
// storage writes, raw payload persistence or recovery authorization.
public sealed class PostgresNativeEvidenceCollector(ApplicationDbContext db)
{
    internal async Task ObserveBackupAsync(Backup backup, IReadOnlyCollection<BackupIntegrityService.Artifact> artifacts, CancellationToken ct)
    {
        // Legacy unbound backups do not gain a storage identity from today's database config.
        if (!backup.StorageConfigId.HasValue)
        {
            await InvalidateBackupAsync(backup, ct);
            return;
        }
        var row = await BackupRow(backup, ct);
        ClearBase(row);
        row.SourceManifestSha256 = backup.ManifestSha256;
        if (backup.Type != DunckOps.Domain.Enums.BackupType.Full)
        {
            row.State = "unsupported";
            row.ReasonCode = "backup_type_unsupported";
            return;
        }
        var source = backup.DatabaseInstance;
        var storage = source.StorageConfig;
        if (source.Id != backup.DatabaseInstanceId || source.CompanyId != backup.CompanyId ||
            storage is null || storage.Id != backup.StorageConfigId || storage.CompanyId != backup.CompanyId)
        {
            row.State = "invalid";
            row.ReasonCode = "backup_scope_mismatch";
            return;
        }
        var prefix = WalGStoragePaths.RelativePrefix(storage.Prefix, source.Name) + "/basebackups_005/";
        var metadata = artifacts.Where(a => a.Key == $"{prefix}{backup.StoragePath}/metadata.json").ToArray();
        var sentinel = artifacts.Where(a => a.Key == $"{prefix}{backup.StoragePath}_backup_stop_sentinel.json").ToArray();
        if (metadata.Length != 1 || sentinel.Length != 1)
        {
            row.State = "pending";
            row.ReasonCode = "backup_metadata_missing_or_ambiguous";
            return;
        }
        if (metadata[0].Key.Length > 1500 || sentinel[0].Key.Length > 1500 ||
            metadata[0].ObjectVersion?.Length > 255 || sentinel[0].ObjectVersion?.Length > 255)
        {
            row.State = "unsupported";
            row.ReasonCode = "metadata_provenance_over_limit";
            return;
        }
        row.MetadataObjectKey = metadata[0].Key;
        row.MetadataSha256 = metadata[0].Sha256;
        row.MetadataObjectVersion = metadata[0].ObjectVersion;
        row.SentinelObjectKey = sentinel[0].Key;
        row.SentinelSha256 = sentinel[0].Sha256;
        row.SentinelObjectVersion = sentinel[0].ObjectVersion;
        var observation = PostgresNativeEvidenceReader.ReadBase(backup.StoragePath ?? "", metadata[0].MetadataBytes, sentinel[0].MetadataBytes);
        row.State = observation.State;
        row.ReasonCode = observation.ReasonCode;
        row.SystemIdentifier = observation.SystemIdentifier;
        row.PgVersion = observation.PgVersion;
        row.Timeline = observation.Timeline;
        row.StartLsn = observation.StartLsn;
        row.FinishLsn = observation.FinishLsn;
    }

    internal async Task InvalidateBackupAsync(Backup backup, CancellationToken ct)
    {
        if (!backup.StorageConfigId.HasValue)
        {
            var existing = db.PostgresBackupEvidence.Local.FirstOrDefault(x => x.BackupId == backup.Id) ??
                await db.PostgresBackupEvidence.SingleOrDefaultAsync(x => x.BackupId == backup.Id, ct);
            if (existing is not null)
            {
                ClearBase(existing);
                existing.State = "invalid";
                existing.ReasonCode = "backup_storage_binding_missing";
                existing.ObservedAt = DateTime.UtcNow;
                existing.MarkAsUpdated();
            }
            return;
        }
        var row = await BackupRow(backup, ct);
        ClearBase(row);
        row.State = "invalid";
        row.ReasonCode = "backup_integrity_unavailable";
    }

    private async Task<PostgresBackupEvidence> BackupRow(Backup backup, CancellationToken ct)
    {
        var row = db.PostgresBackupEvidence.Local.FirstOrDefault(x => x.BackupId == backup.Id) ??
            await db.PostgresBackupEvidence.SingleOrDefaultAsync(x => x.BackupId == backup.Id, ct);
        if (row is null)
        {
            row = new PostgresBackupEvidence { BackupId = backup.Id };
            db.PostgresBackupEvidence.Add(row);
        }
        row.CompanyId = backup.CompanyId;
        row.DatabaseInstanceId = backup.DatabaseInstanceId;
        row.StorageConfigId = backup.StorageConfigId ?? throw new InvalidOperationException("Backup storage binding required.");
        row.CollectorVersion = PostgresNativeEvidenceReader.CollectorVersion;
        row.ObservedAt = DateTime.UtcNow;
        row.MarkAsUpdated();
        return row;
    }

    private static void ClearBase(PostgresBackupEvidence row)
    {
        row.SourceManifestSha256 = null;
        row.MetadataObjectKey = row.MetadataObjectVersion = row.MetadataSha256 = null;
        row.SentinelObjectKey = row.SentinelObjectVersion = row.SentinelSha256 = null;
        row.SystemIdentifier = row.StartLsn = row.FinishLsn = null;
        row.PgVersion = null;
        row.Timeline = null;
    }

    internal Task<Dictionary<Guid, string>> ObservedWalHashesAsync(DatabaseInstance database, CancellationToken ct) =>
        db.PostgresWalEvidence.AsNoTracking().Where(x => x.CompanyId == database.CompanyId &&
            x.DatabaseInstanceId == database.Id && x.StorageConfigId == database.StorageConfigId &&
            x.CollectorVersion == PostgresNativeEvidenceReader.CollectorVersion)
            .ToDictionaryAsync(x => x.WalArchiveArtifactId, x => x.SourceSha256, ct);

    internal async Task ObserveWalAsync(WalArchiveArtifact artifact, PostgresNativeEvidenceReader.Digest digest, CancellationToken ct)
    {
        var row = db.PostgresWalEvidence.Local.FirstOrDefault(x => x.WalArchiveArtifactId == artifact.Id) ??
            await db.PostgresWalEvidence.SingleOrDefaultAsync(x => x.WalArchiveArtifactId == artifact.Id, ct);
        if (row is null)
        {
            row = new PostgresWalEvidence { WalArchiveArtifactId = artifact.Id };
            db.PostgresWalEvidence.Add(row);
        }
        var observation = PostgresNativeEvidenceReader.ReadWal(artifact.ObjectKey, digest);
        row.CompanyId = artifact.CompanyId;
        row.DatabaseInstanceId = artifact.DatabaseInstanceId;
        row.StorageConfigId = artifact.StorageConfigId;
        row.CollectorVersion = PostgresNativeEvidenceReader.CollectorVersion;
        row.SourceSha256 = digest.Sha256;
        row.ObjectVersion = artifact.ObjectVersion;
        row.ObservedAt = DateTime.UtcNow;
        row.State = observation.State;
        row.ReasonCode = observation.ReasonCode;
        row.SystemIdentifier = observation.SystemIdentifier;
        row.PgMajor = observation.PgMajor;
        row.Timeline = observation.Timeline;
        row.SegmentBytes = observation.SegmentBytes;
        row.PageAddressLsn = observation.PageAddressLsn;
        row.MarkAsUpdated();
    }
}
