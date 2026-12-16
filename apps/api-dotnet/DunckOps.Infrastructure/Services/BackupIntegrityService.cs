using System.Security.Cryptography;
using System.Text;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Infrastructure.Storage;
using DunckOps.Application.Common.Observability;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Infrastructure.Services;

public sealed class BackupIntegrityService : IBackupIntegrityService
{
    private readonly IEncryptionService _encryptionService;
    private readonly DunckOpsMetrics _metrics;
    private readonly IApplicationDbContext _context;
    private readonly PostgresNativeEvidenceCollector _nativeEvidence;

    public BackupIntegrityService(
        IEncryptionService encryptionService,
        DunckOpsMetrics metrics,
        IApplicationDbContext context,
        PostgresNativeEvidenceCollector nativeEvidence)
    {
        _encryptionService = encryptionService;
        _metrics = metrics;
        _context = context;
        _nativeEvidence = nativeEvidence;
    }

    public async Task VerifyAsync(Backup backup, CancellationToken cancellationToken)
    {
        if (backup.DatabaseInstance.Engine != DatabaseEngine.Postgresql)
        {
            // Metadata hashes are not evidence of artifact integrity. Fail closed until
            // this engine's native artifact verifier has checked the actual payload.
            backup.IsVerified = false;
            backup.VerifiedAt = null;
            backup.IntegrityVerifiedAt = null;
            backup.IntegrityCheckedAt = DateTime.UtcNow;
            var message = LocalizedText.Select(
                "A integridade exige verificação dos arquivos de backup nativos. Metadados não comprovam um backup recuperável.",
                "Integrity requires verification of native backup files. Metadata does not prove a recoverable backup.");
            backup.IntegrityError = message;
            await _context.SaveChangesAsync(cancellationToken);
            throw new InvalidOperationException(message);
        }

        var storage = backup.DatabaseInstance.StorageConfig
            ?? throw new InvalidOperationException(LocalizedText.Select("Storage do backup não foi carregado.", "The backup storage was not loaded."));
        if (string.IsNullOrWhiteSpace(backup.StoragePath))
            throw new InvalidOperationException(LocalizedText.Select("O backup concluído não informou o caminho WAL-G.", "The completed backup did not report the WAL-G path."));

        try
        {
            var expectedManifest = backup.ManifestSha256;
            var artifacts = await ReadArtifactsAsync(storage, backup, cancellationToken);

            if (artifacts.Count == 0)
                throw new InvalidOperationException(LocalizedText.Select("Nenhum artefato do backup foi encontrado no storage.", "No backup artifact was found in storage."));
            if (!HasCompleteWalGArtifactSet(artifacts))
                throw new InvalidDataException(LocalizedText.Select("O conjunto de artefatos WAL-G está incompleto: metadados ou payload do backup não foram encontrados.", "The WAL-G artifact set is incomplete: backup metadata or payload was not found."));

            long totalBytes = 0;
            foreach (var artifact in artifacts) totalBytes += artifact.Size;

            var actualManifest = ComputeManifestHash(artifacts);
            if (!string.IsNullOrWhiteSpace(expectedManifest) &&
                !string.Equals(expectedManifest, actualManifest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(LocalizedText.Select("O manifesto atual do backup diverge da evidência registrada.", "The current backup manifest differs from the recorded evidence."));

            backup.ManifestSha256 = actualManifest;
            backup.ArtifactCount = artifacts.Count;
            backup.SizeBytes = totalBytes;
            backup.IntegrityVerifiedAt = DateTime.UtcNow;
            backup.IntegrityCheckedAt = DateTime.UtcNow;
            backup.IntegrityError = null;
            await SynchronizeArtifactsAsync(backup, storage, artifacts, cancellationToken);
            await _nativeEvidence.ObserveBackupAsync(backup, artifacts, cancellationToken);
            await ResolveIntegrityAlertAsync(backup, cancellationToken);
            await _context.SaveChangesAsync(cancellationToken);
            _metrics.BackupIntegrityChecksTotal.Add(1, new KeyValuePair<string, object?>("status", "success"));
        }
        catch (Exception ex)
        {
            await _nativeEvidence.InvalidateBackupAsync(backup, cancellationToken);
            backup.IntegrityCheckedAt = DateTime.UtcNow;
            backup.IntegrityError = ex.Message.Length <= 1000 ? ex.Message : ex.Message[..1000];
            await EnsureIntegrityAlertAsync(backup, cancellationToken);
            await _context.SaveChangesAsync(cancellationToken);
            _metrics.BackupIntegrityChecksTotal.Add(1, new KeyValuePair<string, object?>("status", "failure"));
            throw;
        }
    }

    public async Task VerifyReplicaAsync(Backup backup, StorageConfig replicaStorage, CancellationToken cancellationToken)
    {
        var primaryStorage = backup.DatabaseInstance.StorageConfig
            ?? throw new InvalidOperationException(LocalizedText.Select("Storage primário do backup não foi carregado.", "The primary backup storage was not loaded."));
        var artifacts = await _context.BackupArtifacts
            .Where(a => a.BackupId == backup.Id)
            .ToListAsync(cancellationToken);
        if (artifacts.Count == 0 || artifacts.Count != backup.ArtifactCount)
            throw new InvalidDataException(LocalizedText.Select("O catálogo de artefatos do backup está incompleto para validar a réplica.", "The backup artifact catalog is incomplete to validate the replica."));

        using var store = ObjectStoreFactory.Create(replicaStorage, _encryptionService);
        try
        {
            foreach (var artifact in artifacts)
            {
                var relativePath = GetRelativeObjectPath(primaryStorage, backup.DatabaseInstance.Name, artifact.ObjectKey);
                var replicaKey = JoinObjectKey(replicaStorage.Prefix, backup.DatabaseInstance.Name, relativePath);
                var opened = await store.OpenReadAsync(replicaKey, null, cancellationToken)
                    ?? throw new FileNotFoundException(LocalizedText.Select("Artefato ausente na réplica.", "Artifact missing in the replica."), replicaKey);
                long actualSize;
                string actualHash;
                await using (var content = opened.Content)
                {
                    actualSize = opened.Length;
                    actualHash = Convert.ToHexString(await SHA256.HashDataAsync(content, cancellationToken)).ToLowerInvariant();
                }

                if (actualSize != artifact.SizeBytes || !string.Equals(actualHash, artifact.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(LocalizedText.Select($"Checksum divergente na réplica para o artefato {relativePath}.", $"Checksum mismatch in the replica for artifact {relativePath}."));

                artifact.ReplicaStorageConfigId = replicaStorage.Id;
                artifact.ReplicaVerifiedAt = DateTime.UtcNow;
                artifact.ReplicationError = null;
                artifact.MarkAsUpdated();
            }
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            foreach (var artifact in artifacts)
            {
                artifact.ReplicaStorageConfigId = replicaStorage.Id;
                artifact.ReplicaVerifiedAt = null;
                artifact.ReplicationError = ex.Message.Length <= 1000 ? ex.Message : ex.Message[..1000];
                artifact.MarkAsUpdated();
            }
            await _context.SaveChangesAsync(cancellationToken);
            throw;
        }
    }

    private async Task SynchronizeArtifactsAsync(
        Backup backup,
        StorageConfig storage,
        IReadOnlyCollection<Artifact> artifacts,
        CancellationToken cancellationToken)
    {
        var existing = await _context.BackupArtifacts
            .Where(x => x.BackupId == backup.Id)
            .ToDictionaryAsync(x => x.ObjectKey, StringComparer.Ordinal, cancellationToken);
        var observedKeys = artifacts.Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
        var verifiedAt = DateTime.UtcNow;

        foreach (var artifact in artifacts)
        {
            if (!existing.TryGetValue(artifact.Key, out var entity))
            {
                entity = new BackupArtifact
                {
                    CompanyId = backup.CompanyId,
                    BackupId = backup.Id,
                    StorageConfigId = storage.Id,
                    ObjectKey = artifact.Key
                };
                _context.BackupArtifacts.Add(entity);
            }
            else if (entity.SizeBytes != artifact.Size ||
                     !string.Equals(entity.Sha256, artifact.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                entity.ReplicaStorageConfigId = null;
                entity.ReplicaVerifiedAt = null;
                entity.ReplicationError = "O artefato primário mudou após a última confirmação da réplica.";
            }

            entity.SizeBytes = artifact.Size;
            entity.Sha256 = artifact.Sha256;
            entity.ChecksumVerifiedAt = verifiedAt;
            entity.MarkAsUpdated();
        }

        var removed = existing.Values.Where(x => !observedKeys.Contains(x.ObjectKey)).ToList();
        if (removed.Count > 0)
        {
            _context.BackupArtifacts.RemoveRange(removed);
        }
    }

    private async Task EnsureIntegrityAlertAsync(Backup backup, CancellationToken cancellationToken)
    {
        var exists = await _context.Alerts.AnyAsync(a =>
            a.CompanyId == backup.CompanyId &&
            a.Type == AlertType.BackupIntegrityFailed &&
            a.ResourceType == "backup" &&
            a.ResourceId == backup.Id &&
            a.ResolvedAt == null,
            cancellationToken);
        if (exists) return;

        _context.Alerts.Add(new Alert
        {
            CompanyId = backup.CompanyId,
            Type = AlertType.BackupIntegrityFailed,
            Severity = AlertSeverity.Critical,
            ResourceType = "backup",
            ResourceId = backup.Id,
            Message = $"A integridade do backup {backup.BackupName} não pôde ser comprovada: {backup.IntegrityError}"
        });
    }

    private async Task ResolveIntegrityAlertAsync(Backup backup, CancellationToken cancellationToken)
    {
        var alerts = await _context.Alerts.Where(a =>
            a.CompanyId == backup.CompanyId &&
            a.Type == AlertType.BackupIntegrityFailed &&
            a.ResourceType == "backup" &&
            a.ResourceId == backup.Id &&
            a.ResolvedAt == null)
            .ToListAsync(cancellationToken);
        foreach (var alert in alerts)
        {
            alert.ResolvedAt = DateTime.UtcNow;
            alert.ResolutionReason = "Manifesto e artefatos do backup foram revalidados com sucesso.";
            alert.MarkAsUpdated();
        }
    }

    private async Task<List<Artifact>> ReadArtifactsAsync(StorageConfig storage, Backup backup, CancellationToken cancellationToken)
    {
        using var store = ObjectStoreFactory.Create(storage, _encryptionService);
        var prefix = string.Join('/', new[] { Normalize(storage.Prefix), backup.DatabaseInstance.Name }
            .Where(x => !string.IsNullOrWhiteSpace(x)));
        var objects = new List<StoredObject>();
        await foreach (var item in store.ListAsync(prefix, cancellationToken))
            if (IsBackupArtifact(item.Key, backup.StoragePath!)) objects.Add(item);

        var result = new List<Artifact>();
        foreach (var item in objects)
        {
            var opened = await store.OpenReadAsync(item.Key, null, cancellationToken)
                ?? throw new InvalidDataException(LocalizedText.Select(
                    "O artefato de backup mudou durante a verificação.", "The backup artifact changed during verification."));
            await using var content = opened.Content;
            var capture = PostgresNativeEvidenceReader.IsMetadataObject(item.Key, backup.StoragePath!)
                ? PostgresNativeEvidenceReader.MaximumMetadataBytes : 0;
            var digest = await PostgresNativeEvidenceReader.ReadAsync(content, capture, cancellationToken);
            if (digest.Size != opened.Length || digest.Size != item.Size)
                throw new InvalidDataException(LocalizedText.Select(
                    "O artefato de backup mudou durante a verificação.", "The backup artifact changed during verification."));
            result.Add(new Artifact(item.Key, digest.Size, digest.Sha256,
                capture > 0 && digest.CaptureComplete ? digest.Prefix : null, opened.VersionId));
        }
        return result;
    }

    private static bool IsBackupArtifact(string key, string backupName) =>
        key.Contains($"/basebackups_005/{backupName}/", StringComparison.Ordinal) ||
        key.EndsWith($"/basebackups_005/{backupName}", StringComparison.Ordinal) ||
        key.EndsWith($"/base_{backupName}_backup_stop_sentinel.json", StringComparison.Ordinal) ||
        key.EndsWith($"/{backupName}_backup_stop_sentinel.json", StringComparison.Ordinal);

    private static string Normalize(string? value) => value?.Trim().Trim('/') ?? string.Empty;

    private static string JoinObjectKey(params string?[] parts) =>
        string.Join('/', parts.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim('/')));

    private static string GetRelativeObjectPath(StorageConfig storage, string databaseName, string objectKey)
    {
        var root = JoinObjectKey(storage.Prefix, databaseName);
        var prefix = string.IsNullOrEmpty(root) ? string.Empty : root + "/";
        if (!objectKey.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidDataException(LocalizedText.Select("A chave do artefato não pertence ao prefixo do backup primário.", "The artifact key does not belong to the primary backup prefix."));
        return objectKey[prefix.Length..];
    }

    internal static string ComputeManifestHash(IEnumerable<Artifact> artifacts)
    {
        using var manifest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var artifact in artifacts.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            var entry = Encoding.UTF8.GetBytes($"{artifact.Key}\n{artifact.Size}\n{artifact.Sha256}\n");
            manifest.AppendData(entry);
        }
        return Convert.ToHexString(manifest.GetHashAndReset()).ToLowerInvariant();
    }

    internal static bool HasCompleteWalGArtifactSet(IEnumerable<Artifact> artifacts)
    {
        var keys = artifacts.Select(a => a.Key.Replace('\\', '/')).ToList();
        return keys.Any(key => key.EndsWith("/metadata.json", StringComparison.OrdinalIgnoreCase)) &&
               keys.Any(key => key.Contains("/tar_partitions/", StringComparison.OrdinalIgnoreCase));
    }

    internal sealed record Artifact(string Key, long Size, string Sha256, byte[]? MetadataBytes = null, string? ObjectVersion = null)
    {
        public override string ToString() => nameof(Artifact);
    }
}
