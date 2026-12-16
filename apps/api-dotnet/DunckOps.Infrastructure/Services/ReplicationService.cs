using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace DunckOps.Infrastructure.Services;

public class ReplicationService : IReplicationService
{
    private readonly IApplicationDbContext _context;
    private readonly IEncryptionService _encryptionService;
    private readonly IConfiguration _configuration;
    private readonly ILogger<ReplicationService> _logger;

    public ReplicationService(
        IApplicationDbContext context,
        IEncryptionService encryptionService,
        IConfiguration configuration,
        ILogger<ReplicationService> logger)
    {
        _context = context;
        _encryptionService = encryptionService;
        _configuration = configuration;
        _logger = logger;
    }

    private class ReplicationFileInfo
    {
        public string Key { get; set; } = string.Empty;
        public string RelativePath { get; set; } = string.Empty;
        public long Size { get; set; }
        public DateTime LastModified { get; set; }
        public string? ExpectedSha256 { get; set; }
    }

    public async Task ReplicateDatabaseBackupsAsync(Guid databaseInstanceId, CancellationToken cancellationToken)
    {
        try
        {
            _logger.LogInformation("Iniciando rotina de replicação geográfica para o banco {DatabaseId}", databaseInstanceId);

            var database = await _context.DatabaseInstances
                .Include(d => d.StorageConfig)
                    .ThenInclude(s => s!.AccessKeySecret)
                .Include(d => d.StorageConfig)
                    .ThenInclude(s => s!.SecretKeySecret)
                .FirstOrDefaultAsync(d => d.Id == databaseInstanceId, cancellationToken);

            if (database == null)
            {
                _logger.LogError("Base de dados {DatabaseId} não encontrada.", databaseInstanceId);
                return;
            }

            var primaryStorage = database.StorageConfig;
            if (primaryStorage == null)
            {
                _logger.LogInformation("Nenhum storage configurado na base {DatabaseId}. Pulando replicação.", databaseInstanceId);
                return;
            }

            if (!primaryStorage.ReplicationStorageConfigId.HasValue)
            {
                _logger.LogInformation("Nenhum storage secundário configurado para replicação no storage {StorageId}. Replicação desativada.", primaryStorage.Id);
                return;
            }

            // Buscar storage secundário/réplica
            var replicaStorage = await _context.StorageConfigs
                .Include(s => s.AccessKeySecret)
                .Include(s => s.SecretKeySecret)
                .FirstOrDefaultAsync(s => s.Id == primaryStorage.ReplicationStorageConfigId.Value, cancellationToken);

            if (replicaStorage == null ||
                (replicaStorage.Provider != StorageProvider.Local &&
                 (replicaStorage.AccessKeySecret == null ||
                  replicaStorage.SecretKeySecret == null ||
                  string.IsNullOrWhiteSpace(replicaStorage.Bucket))))
            {
                _logger.LogError("Configurações do storage secundário {StorageId} estão incompletas ou inválidas para o banco {DatabaseId}.", primaryStorage.ReplicationStorageConfigId, databaseInstanceId);
                return;
            }

            var primaryBasePrefix = NormalizePrefix(primaryStorage.Prefix);
            var primaryPrefix = JoinPrefix(primaryBasePrefix, database.Name);

            var replicaBasePrefix = NormalizePrefix(replicaStorage.Prefix);
            var replicaPrefix = JoinPrefix(replicaBasePrefix, database.Name);

            var walBatch = Math.Clamp(ParsePositiveInt("Replication:WalBatchSize", 200), 1, 1000);
            var backupBatch = Math.Clamp(ParsePositiveInt("Replication:BackupBatchSize", 20), 1, 200);
            var revalidateBatch = Math.Clamp(ParsePositiveInt("Replication:RevalidateBatchSize", 25), 1, 200);

            var walBacklog = await _context.WalArchiveArtifacts.CountAsync(
                a => a.DatabaseInstanceId == database.Id &&
                     a.StorageConfigId == primaryStorage.Id &&
                     (a.ReplicaStorageConfigId != replicaStorage.Id || a.ReplicaVerifiedAt == null || a.ReplicationError != null),
                cancellationToken);
            var backupBacklog = await _context.BackupArtifacts.CountAsync(
                a => a.Backup.DatabaseInstanceId == database.Id &&
                     a.StorageConfigId == primaryStorage.Id &&
                     (a.ReplicaStorageConfigId != replicaStorage.Id || a.ReplicaVerifiedAt == null || a.ReplicationError != null),
                cancellationToken);

            var pendingWal = await _context.WalArchiveArtifacts
                .Where(a => a.DatabaseInstanceId == database.Id &&
                            a.StorageConfigId == primaryStorage.Id &&
                            (a.ReplicaStorageConfigId != replicaStorage.Id || a.ReplicaVerifiedAt == null || a.ReplicationError != null))
                .OrderBy(a => a.ObjectKey)
                .Take(walBatch)
                .ToListAsync(cancellationToken);

            var pendingBackup = await _context.BackupArtifacts
                .Where(a => a.Backup.DatabaseInstanceId == database.Id &&
                            a.StorageConfigId == primaryStorage.Id &&
                            (a.ReplicaStorageConfigId != replicaStorage.Id || a.ReplicaVerifiedAt == null || a.ReplicationError != null))
                .OrderByDescending(a => a.ChecksumVerifiedAt)
                .Take(backupBatch)
                .ToListAsync(cancellationToken);

            var pendingFiles = pendingWal
                .Select(a => ToReplicationFile(a.ObjectKey, a.SizeBytes, a.ObjectLastModifiedAt, primaryPrefix, primaryBasePrefix, database.Name))
                .Concat(pendingBackup.Select(a => ToReplicationFile(a.ObjectKey, a.SizeBytes, a.ChecksumVerifiedAt, primaryPrefix, primaryBasePrefix, database.Name)))
                .ToList();

            var auxiliaryFiles = await ListAuxiliaryBackupFilesAsync(primaryStorage, primaryPrefix, cancellationToken);
            var pendingKeys = pendingFiles.Select(file => file.Key).ToHashSet(StringComparer.Ordinal);
            pendingFiles.AddRange(auxiliaryFiles.Where(file => !pendingKeys.Contains(file.Key)));
            pendingKeys = pendingFiles.Select(file => file.Key).ToHashSet(StringComparer.Ordinal);
            var replicaRevalidationCutoff = DateTime.UtcNow.AddDays(-7);
            var staleWal = await _context.WalArchiveArtifacts
                .AsNoTracking()
                .Where(a => a.DatabaseInstanceId == database.Id &&
                            a.StorageConfigId == primaryStorage.Id &&
                            a.ReplicaStorageConfigId == replicaStorage.Id &&
                            a.ReplicaVerifiedAt != null &&
                            a.ReplicaVerifiedAt < replicaRevalidationCutoff &&
                            a.ReplicationError == null)
                .OrderBy(a => a.ReplicaVerifiedAt)
                .Take(revalidateBatch)
                .ToListAsync(cancellationToken);
            var filesToReconcile = staleWal
                .Where(a => !pendingKeys.Contains(a.ObjectKey))
                .Select(a => ToReplicationFile(a.ObjectKey, a.SizeBytes, a.ObjectLastModifiedAt, primaryPrefix, primaryBasePrefix, database.Name))
                .ToList();

            var evidenceKeys = pendingKeys
                .Concat(filesToReconcile.Select(file => file.Key))
                .ToHashSet(StringComparer.Ordinal);
            var walArtifacts = await _context.WalArchiveArtifacts
                .Where(a => a.DatabaseInstanceId == database.Id && a.StorageConfigId == primaryStorage.Id && evidenceKeys.Contains(a.ObjectKey))
                .ToDictionaryAsync(a => a.ObjectKey, StringComparer.Ordinal, cancellationToken);
            var backupArtifacts = await _context.BackupArtifacts
                .Where(a => a.Backup.DatabaseInstanceId == database.Id && a.StorageConfigId == primaryStorage.Id && evidenceKeys.Contains(a.ObjectKey))
                .ToDictionaryAsync(a => a.ObjectKey, StringComparer.Ordinal, cancellationToken);

            _logger.LogInformation(
                "Backlog de replicação do banco {DatabaseId}: {WalBacklog} WAL, {BackupBacklog} artefatos de backup. Lote: {Pending} cópias, {Reconcile} revalidações.",
                database.Id,
                walBacklog,
                backupBacklog,
                pendingFiles.Count,
                filesToReconcile.Count);

            var replicatedCount = 0;
            using var primaryStore = OpenStore(primaryStorage);
            using var replicaStore = OpenStore(replicaStorage);

            {
                foreach (var file in pendingFiles)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var targetKey = JoinPrefix(replicaPrefix, file.RelativePath);

                    _logger.LogInformation("Replicando arquivo: {RelativeKey} ({SizeBytes} bytes) para o storage secundário...", file.RelativePath, file.Size);

                    try
                    {
                        await CopyObjectAsync(primaryStore, replicaStore, replicaStorage, file.Key, targetKey, file.Size, cancellationToken);

                        var verified = await VerifyReplicaFileAsync(
                            replicaStore,
                            targetKey,
                            file.Size,
                            GetExpectedSha256(file.Key, walArtifacts, backupArtifacts) ?? file.ExpectedSha256,
                            cancellationToken);
                        await RecordReplicationEvidenceAsync(replicaStorage.Id, file.Key, verified, walArtifacts, backupArtifacts);

                        if (!verified)
                        {
                            throw new InvalidOperationException(LocalizedText.Select("O objeto replicado não confirmou tamanho e checksum no storage secundário.", "The replicated object did not confirm size and checksum in the secondary storage."));
                        }

                        replicatedCount++;
                        _logger.LogInformation("Arquivo {RelativeKey} replicado com sucesso.", file.RelativePath);
                    }
                    catch (Exception ex)
                    {
                        await RecordReplicationEvidenceAsync(replicaStorage.Id, file.Key, false, walArtifacts, backupArtifacts, ex.Message);
                        _logger.LogError(ex, "Falha ao replicar o arquivo {RelativeKey}. Pulando para o próximo.", file.RelativePath);
                    }
                }

                foreach (var file in filesToReconcile)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var targetKey = JoinPrefix(replicaPrefix, file.RelativePath);
                    try
                    {
                        var verified = await VerifyReplicaFileAsync(
                            replicaStore,
                            targetKey,
                            file.Size,
                            GetExpectedSha256(file.Key, walArtifacts, backupArtifacts) ?? file.ExpectedSha256,
                            cancellationToken);
                        await RecordReplicationEvidenceAsync(replicaStorage.Id, file.Key, verified, walArtifacts, backupArtifacts,
                            verified ? null : "Checksum da réplica diverge do objeto primário.");
                    }
                    catch (Exception ex)
                    {
                        await RecordReplicationEvidenceAsync(replicaStorage.Id, file.Key, false, walArtifacts, backupArtifacts, ex.Message);
                        _logger.LogError(ex, "Falha ao reconciliar a réplica existente {RelativeKey}.", file.RelativePath);
                    }
                }

                await _context.SaveChangesAsync(cancellationToken);
            }

            if (replicatedCount > 0)
            {
                _logger.LogInformation("Concluída replicação geográfica do banco {DatabaseId}. {Count} arquivos replicados.", database.Id, replicatedCount);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erro crítico na rotina de replicação geográfica do banco {DatabaseId}", databaseInstanceId);
        }
    }

    public async Task<StorageCopyResult> CopyDatabaseStorageAsync(
        Guid databaseInstanceId,
        Guid sourceStorageConfigId,
        Guid targetStorageConfigId,
        CancellationToken cancellationToken)
    {
        var database = await _context.DatabaseInstances
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == databaseInstanceId, cancellationToken)
            ?? throw new InvalidOperationException($"Database {databaseInstanceId} not found.");

        var storages = await _context.StorageConfigs
            .Include(s => s.AccessKeySecret)
            .Include(s => s.SecretKeySecret)
            .Where(s => s.Id == sourceStorageConfigId || s.Id == targetStorageConfigId)
            .ToListAsync(cancellationToken);
        var sourceStorage = storages.FirstOrDefault(s => s.Id == sourceStorageConfigId)
            ?? throw new InvalidOperationException($"Source storage {sourceStorageConfigId} not found.");
        var targetStorage = storages.FirstOrDefault(s => s.Id == targetStorageConfigId)
            ?? throw new InvalidOperationException($"Target storage {targetStorageConfigId} not found.");

        if (sourceStorage.CompanyId != database.CompanyId || targetStorage.CompanyId != database.CompanyId)
        {
            throw new InvalidOperationException("Source and target storages must belong to the database company.");
        }

        var sourceBasePrefix = NormalizePrefix(sourceStorage.Prefix);
        var sourcePrefix = JoinPrefix(sourceBasePrefix, database.Name);
        var targetBasePrefix = NormalizePrefix(targetStorage.Prefix);
        var targetPrefix = JoinPrefix(targetBasePrefix, database.Name);

        using var sourceStore = OpenStore(sourceStorage);
        using var targetStore = OpenStore(targetStorage);
        {
            var sourceFiles = await ListStorageFilesAsync(sourceStore, sourcePrefix, cancellationToken);
            var targetFiles = await ListStorageFilesAsync(targetStore, targetPrefix, cancellationToken);
            var targetFilesByPath = targetFiles.ToDictionary(f => f.RelativePath, StringComparer.OrdinalIgnoreCase);

            var walArtifacts = await _context.WalArchiveArtifacts
                .Where(a => a.DatabaseInstanceId == database.Id && a.StorageConfigId == sourceStorage.Id)
                .ToDictionaryAsync(a => a.ObjectKey, StringComparer.Ordinal, cancellationToken);
            var backupArtifacts = await _context.BackupArtifacts
                .Where(a => a.Backup.DatabaseInstanceId == database.Id && a.StorageConfigId == sourceStorage.Id)
                .ToDictionaryAsync(a => a.ObjectKey, StringComparer.Ordinal, cancellationToken);

            var verificationStartedAt = DateTime.UtcNow;
            var copiedFiles = 0;
            var verifiedFiles = 0;
            foreach (var sourceFile in sourceFiles.OrderBy(f => f.LastModified))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var targetKey = JoinPrefix(targetPrefix, sourceFile.RelativePath);
                var sourceSha256 = await ComputeStorageFileSha256Async(sourceStore, sourceFile.Key, cancellationToken);

                var needsCopy = !targetFilesByPath.TryGetValue(sourceFile.RelativePath, out var targetFile) ||
                    targetFile.Size != sourceFile.Size;
                if (!needsCopy)
                {
                    var targetSha256 = await ComputeStorageFileSha256Async(targetStore, targetFile!.Key, cancellationToken);
                    needsCopy = !string.Equals(sourceSha256, targetSha256, StringComparison.OrdinalIgnoreCase);
                }

                if (needsCopy)
                {
                    await CopyObjectAsync(sourceStore, targetStore, targetStorage, sourceFile.Key, targetKey, sourceFile.Size, cancellationToken);
                    copiedFiles++;
                }

                var copiedSha256 = await ComputeStorageFileSha256Async(targetStore, targetKey, cancellationToken);
                var verified = string.Equals(sourceSha256, copiedSha256, StringComparison.OrdinalIgnoreCase);
                await RecordReplicationEvidenceAsync(
                    targetStorage.Id,
                    sourceFile.Key,
                    verified,
                    walArtifacts,
                    backupArtifacts,
                    verified ? null : "Checksum do objeto copiado diverge da origem.");
                if (!verified)
                {
                    await _context.SaveChangesAsync(cancellationToken);
                    throw new InvalidOperationException($"Checksum validation failed for {sourceFile.RelativePath}.");
                }

                verifiedFiles++;
            }

            var missingWalArtifacts = walArtifacts.Values
                .Where(a => a.ReplicaStorageConfigId != targetStorage.Id ||
                    a.ReplicaVerifiedAt < verificationStartedAt ||
                    a.ReplicationError != null)
                .ToList();
            var missingBackupArtifacts = backupArtifacts.Values
                .Where(a => a.ReplicaStorageConfigId != targetStorage.Id ||
                    a.ReplicaVerifiedAt < verificationStartedAt ||
                    a.ReplicationError != null)
                .ToList();
            foreach (var artifact in missingWalArtifacts)
            {
                artifact.ReplicaStorageConfigId = null;
                artifact.ReplicaVerifiedAt = null;
                artifact.ReplicationError = "Objeto registrado não foi encontrado ou verificado no storage de origem.";
                artifact.MarkAsUpdated();
            }
            foreach (var artifact in missingBackupArtifacts)
            {
                artifact.ReplicaStorageConfigId = null;
                artifact.ReplicaVerifiedAt = null;
                artifact.ReplicationError = "Objeto registrado não foi encontrado ou verificado no storage de origem.";
                artifact.MarkAsUpdated();
            }
            if (missingWalArtifacts.Count > 0 || missingBackupArtifacts.Count > 0)
            {
                _logger.LogWarning(
                    "Storage migration for database {DatabaseId} skipped {WalCount} orphan WAL artifacts and {BackupCount} orphan backup artifacts.",
                    database.Id,
                    missingWalArtifacts.Count,
                    missingBackupArtifacts.Count);
            }

            await _context.SaveChangesAsync(cancellationToken);
            return new StorageCopyResult(sourceFiles.Count, copiedFiles, verifiedFiles);
        }
    }

    private static async Task<List<ReplicationFileInfo>> ListStorageFilesAsync(IObjectStore store, string databasePrefix, CancellationToken cancellationToken)
    {
        var files = new List<ReplicationFileInfo>();
        await foreach (var item in store.ListAsync(EnsurePrefixDelimiter(databasePrefix), cancellationToken))
            files.Add(new ReplicationFileInfo
            {
                Key = item.Key,
                RelativePath = GetRelativeKey(item.Key, databasePrefix),
                Size = item.Size,
                LastModified = item.LastModifiedUtc ?? DateTime.UtcNow
            });
        return files;
    }

    private async Task<List<ReplicationFileInfo>> ListAuxiliaryBackupFilesAsync(StorageConfig storage, string databasePrefix, CancellationToken cancellationToken)
    {
        using var store = OpenStore(storage);
        var auxiliaryFiles = (await ListStorageFilesAsync(store, databasePrefix, cancellationToken))
            .Where(file => file.RelativePath.Contains("backup_stop_sentinel", StringComparison.OrdinalIgnoreCase) ||
                           file.RelativePath.EndsWith(".history", StringComparison.OrdinalIgnoreCase))
            .ToList();
        foreach (var file in auxiliaryFiles)
            file.ExpectedSha256 = await ComputeStorageFileSha256Async(store, file.Key, cancellationToken);
        return auxiliaryFiles;
    }

    private static async Task<string> ComputeStorageFileSha256Async(IObjectStore store, string key, CancellationToken cancellationToken)
    {
        var opened = await store.OpenReadAsync(key, null, cancellationToken)
            ?? throw new FileNotFoundException(LocalizedText.Select("Objeto ausente no storage.", "Object missing in storage."), key);
        return await ComputeSha256Async(opened.Content, cancellationToken);
    }

    private static async Task CopyObjectAsync(IObjectStore source, IObjectStore target, StorageConfig targetStorage,
        string sourceKey, string targetKey, long size, CancellationToken cancellationToken)
    {
        var opened = await source.OpenReadAsync(sourceKey, null, cancellationToken)
            ?? throw new FileNotFoundException(LocalizedText.Select("Objeto ausente no storage de origem.", "Object missing in the source storage."), sourceKey);
        await using var content = opened.Content;
        // S3 targets keep the streaming multipart upload (unknown-length source, bounded memory); other targets stream directly.
        if (target is S3ObjectStore s3) await UploadStreamAsync(s3.Client, targetStorage, targetKey, content, size, cancellationToken);
        else await target.PutAsync(targetKey, content, size, "application/octet-stream", ifNoneMatch: false, cancellationToken);
    }

    private static async Task UploadStreamAsync(
        IAmazonS3 client,
        StorageConfig storage,
        string key,
        Stream sourceStream,
        long expectedSize,
        CancellationToken cancellationToken)
    {
        var disablePayloadSigning = UsesHttps(storage.Endpoint);
        if (expectedSize == 0)
        {
            using var emptyStream = new MemoryStream(Array.Empty<byte>(), writable: false);
            var emptyRequest = new PutObjectRequest
            {
                BucketName = storage.Bucket,
                Key = key,
                InputStream = emptyStream,
                AutoCloseStream = false,
                UseChunkEncoding = false,
                DisablePayloadSigning = disablePayloadSigning,
                DisableDefaultChecksumValidation = true
            };
            emptyRequest.Headers.ContentLength = 0;
            await client.PutObjectAsync(emptyRequest, cancellationToken);
            return;
        }

        const int minimumPartSize = 16 * 1024 * 1024;
        const int maximumPartSize = 128 * 1024 * 1024;
        var requiredPartSize = (expectedSize + 9_998) / 9_999;
        var alignedPartSize = ((requiredPartSize + 1024 * 1024 - 1) / (1024 * 1024)) * (1024 * 1024);
        var partSize = (int)Math.Clamp(alignedPartSize, minimumPartSize, maximumPartSize);
        if ((expectedSize + partSize - 1) / partSize > 10_000)
        {
            throw new InvalidOperationException("Object is too large for the configured multipart upload limit.");
        }

        var initiateResponse = await client.InitiateMultipartUploadAsync(
            new InitiateMultipartUploadRequest
            {
                BucketName = storage.Bucket,
                Key = key
            },
            cancellationToken);
        var uploadResponses = new List<UploadPartResponse>();
        var buffer = new byte[partSize];
        long uploadedBytes = 0;

        try
        {
            for (var partNumber = 1; uploadedBytes < expectedSize; partNumber++)
            {
                var bytesRead = 0;
                while (bytesRead < buffer.Length)
                {
                    var read = await sourceStream.ReadAsync(
                        buffer.AsMemory(bytesRead, buffer.Length - bytesRead),
                        cancellationToken);
                    if (read == 0) break;
                    bytesRead += read;
                }

                if (bytesRead == 0) break;

                using var partStream = new MemoryStream(buffer, 0, bytesRead, writable: false, publiclyVisible: true);
                uploadResponses.Add(await client.UploadPartAsync(new UploadPartRequest
                {
                    BucketName = storage.Bucket,
                    Key = key,
                    UploadId = initiateResponse.UploadId,
                    PartNumber = partNumber,
                    PartSize = bytesRead,
                    InputStream = partStream,
                    UseChunkEncoding = false,
                    DisablePayloadSigning = disablePayloadSigning,
                    DisableDefaultChecksumValidation = true
                }, cancellationToken));
                uploadedBytes += bytesRead;
            }

            if (uploadedBytes != expectedSize)
            {
                throw new InvalidOperationException(
                    $"Source stream length changed during copy. Expected {expectedSize} bytes, read {uploadedBytes} bytes.");
            }

            var completeRequest = new CompleteMultipartUploadRequest
            {
                BucketName = storage.Bucket,
                Key = key,
                UploadId = initiateResponse.UploadId
            };
            completeRequest.AddPartETags(uploadResponses);
            await client.CompleteMultipartUploadAsync(completeRequest, cancellationToken);
        }
        catch
        {
            try
            {
                await client.AbortMultipartUploadAsync(new AbortMultipartUploadRequest
                {
                    BucketName = storage.Bucket,
                    Key = key,
                    UploadId = initiateResponse.UploadId
                }, CancellationToken.None);
            }
            catch
            {
                // Preserve the original upload failure.
            }

            throw;
        }
    }

    private static bool UsesHttps(string? endpoint) =>
        string.IsNullOrWhiteSpace(endpoint) ||
        Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

    private IObjectStore OpenStore(StorageConfig storage)
    {
        if (storage.Provider is StorageProvider.Local or StorageProvider.Azure or StorageProvider.Sftp)
            return ObjectStoreFactory.Create(storage, _encryptionService);
        var config = new AmazonS3Config
        {
            ForcePathStyle = true,
            AuthenticationRegion = string.IsNullOrWhiteSpace(storage.Region) ? "us-east-1" : storage.Region,
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
        };
        if (!string.IsNullOrWhiteSpace(storage.Endpoint)) config.ServiceURL = storage.Endpoint.TrimEnd('/');
        return new S3ObjectStore(new AmazonS3Client(new BasicAWSCredentials(
            _encryptionService.Decrypt(storage.AccessKeySecret.EncryptedValue),
            _encryptionService.Decrypt(storage.SecretKeySecret.EncryptedValue)), config), storage.Bucket);
    }

    private static async Task<bool> VerifyReplicaFileAsync(IObjectStore store, string targetKey, long expectedSize, string? expectedSha256,
        CancellationToken cancellationToken)
    {
        var metadata = await store.HeadAsync(targetKey, cancellationToken);
        if (metadata is null || metadata.Size != expectedSize) return false;
        if (string.IsNullOrWhiteSpace(expectedSha256)) return true;
        return string.Equals(await ComputeStorageFileSha256Async(store, targetKey, cancellationToken), expectedSha256, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<string> ComputeSha256Async(Stream stream, CancellationToken cancellationToken)
    {
        await using (stream)
        {
            var hash = await SHA256.HashDataAsync(stream, cancellationToken);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
    }

    private static Task RecordReplicationEvidenceAsync(
        Guid replicaStorageId,
        string objectKey,
        bool verified,
        IReadOnlyDictionary<string, WalArchiveArtifact> walArtifacts,
        IReadOnlyDictionary<string, BackupArtifact> backupArtifacts,
        string? error = null)
    {
        if (walArtifacts.TryGetValue(objectKey, out var artifact))
        {
            artifact.ReplicaStorageConfigId = replicaStorageId;
            artifact.ReplicaVerifiedAt = verified ? DateTime.UtcNow : null;
            artifact.ReplicationError = verified ? null : error;
            artifact.MarkAsUpdated();
        }

        if (backupArtifacts.TryGetValue(objectKey, out var backupArtifact))
        {
            backupArtifact.ReplicaStorageConfigId = replicaStorageId;
            backupArtifact.ReplicaVerifiedAt = verified ? DateTime.UtcNow : null;
            backupArtifact.ReplicationError = verified ? null : error;
            backupArtifact.MarkAsUpdated();
        }

        return Task.CompletedTask;
    }

    private static bool HasReplicationError(
        string key,
        IReadOnlyDictionary<string, WalArchiveArtifact> walArtifacts,
        IReadOnlyDictionary<string, BackupArtifact> backupArtifacts) =>
        walArtifacts.TryGetValue(key, out var wal) && !string.IsNullOrWhiteSpace(wal.ReplicationError) ||
        backupArtifacts.TryGetValue(key, out var backup) && !string.IsNullOrWhiteSpace(backup.ReplicationError);

    private static bool NeedsRevalidation(
        string key,
        Guid replicaStorageId,
        DateTime cutoff,
        IReadOnlyDictionary<string, WalArchiveArtifact> walArtifacts,
        IReadOnlyDictionary<string, BackupArtifact> backupArtifacts)
    {
        if (walArtifacts.TryGetValue(key, out var wal))
            return !string.IsNullOrWhiteSpace(wal.Sha256) &&
                (!wal.ReplicaVerifiedAt.HasValue || wal.ReplicaStorageConfigId != replicaStorageId || wal.ReplicaVerifiedAt < cutoff);
        if (backupArtifacts.TryGetValue(key, out var backup))
            return !string.IsNullOrWhiteSpace(backup.Sha256) &&
                (!backup.ReplicaVerifiedAt.HasValue || backup.ReplicaStorageConfigId != replicaStorageId || backup.ReplicaVerifiedAt < cutoff);
        return false;
    }

    private static string? GetExpectedSha256(
        string key,
        IReadOnlyDictionary<string, WalArchiveArtifact> walArtifacts,
        IReadOnlyDictionary<string, BackupArtifact> backupArtifacts)
    {
        if (walArtifacts.TryGetValue(key, out var wal)) return wal.Sha256;
        return backupArtifacts.GetValueOrDefault(key)?.Sha256;
    }

    private ReplicationFileInfo ToReplicationFile(
        string objectKey,
        long size,
        DateTime lastModified,
        string primaryPrefix,
        string primaryBasePrefix,
        string databaseName)
    {
        var relativePath = GetRelativeKey(objectKey, primaryPrefix);
        return new ReplicationFileInfo
        {
            Key = objectKey,
            RelativePath = relativePath,
            Size = size,
            LastModified = lastModified
        };
    }

    private int ParsePositiveInt(string key, int fallback)
    {
        var value = _configuration[key];
        return int.TryParse(value, out var parsed) && parsed > 0 ? parsed : fallback;
    }

    private static string GetRelativeKey(string fullKey, string basePrefix)
    {
        if (string.IsNullOrEmpty(basePrefix)) return fullKey;
        var prefixWithSlash = basePrefix.EndsWith('/') ? basePrefix : basePrefix + "/";
        
        if (fullKey.StartsWith(prefixWithSlash, StringComparison.OrdinalIgnoreCase))
        {
            return fullKey.Substring(prefixWithSlash.Length);
        }

        return fullKey;
    }

    private static string NormalizePrefix(string? prefix)
    {
        return prefix?.Trim().Trim('/') ?? string.Empty;
    }

    private static string JoinPrefix(params string[] parts)
    {
        return string.Join('/', parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim('/')));
    }

    private static string EnsurePrefixDelimiter(string prefix) => prefix.TrimEnd('/') + "/";
}
