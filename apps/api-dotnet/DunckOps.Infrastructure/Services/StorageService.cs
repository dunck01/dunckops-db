using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Amazon.S3;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Infrastructure.Storage;

namespace DunckOps.Infrastructure.Services;

public class StorageService : IStorageService
{
    private readonly IEncryptionService _encryptionService;
    private readonly IDockerAgentRunner? _dockerAgent;

    public StorageService(IEncryptionService encryptionService, IDockerAgentRunner? dockerAgent = null)
    {
        _encryptionService = encryptionService;
        _dockerAgent = dockerAgent;
    }

    public async Task<List<string>> ListBucketsAsync(StorageConfig storageConfig, CancellationToken cancellationToken)
    {
        if (storageConfig.Provider is StorageProvider.Azure or StorageProvider.Sftp or StorageProvider.Local)
        {
            // These destinations have one container/directory: prove write, read and delete there instead of listing accounts.
            return await ProbeConfiguredDestinationAsync(storageConfig, cancellationToken);
        }
        if (storageConfig.AccessKeySecret == null || storageConfig.SecretKeySecret == null)
        {
            throw new InvalidOperationException(LocalizedText.Select("Chaves de acesso não configuradas para o storage.", "Access keys are not configured for the storage."));
        }

        using var client = ObjectStoreFactory.CreateS3Client(storageConfig.Region, storageConfig.Endpoint,
            _encryptionService.Decrypt(storageConfig.AccessKeySecret.EncryptedValue), _encryptionService.Decrypt(storageConfig.SecretKeySecret.EncryptedValue));
        try
        {
            var response = await client.ListBucketsAsync(cancellationToken);
            return response?.Buckets?.Select(b => b.BucketName).ToList() ?? new List<string>();
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.Forbidden || ex.ErrorCode == "AccessDenied")
        {
            // Least-privilege keys (Cloudflare R2 "Object Read & Write" limited to one bucket, AWS bucket policies) cannot
            // list the account's buckets but can use the configured one: prove write, read and delete there instead.
            try
            {
                return await ProbeConfiguredDestinationAsync(storageConfig, cancellationToken);
            }
            catch (ObjectStoreException)
            {
                throw new InvalidOperationException(LocalizedText.Select(
                    $"Estas credenciais não conseguem gravar no bucket '{storageConfig.Bucket}'. Confira o nome do bucket e se a chave tem permissão de leitura e gravação nele.",
                    $"These credentials cannot write to the bucket '{storageConfig.Bucket}'. Check the bucket name and that the key has read and write permission on it."));
            }
        }
    }

    // Writes, reads back and deletes a tiny object at the root of the configured bucket/container/directory.
    private async Task<List<string>> ProbeConfiguredDestinationAsync(StorageConfig storageConfig, CancellationToken cancellationToken)
    {
        using var store = ObjectStoreFactory.Create(storageConfig, _encryptionService);
        // At the root, not in a subfolder: proves the destination itself is writable (new prefixes are created there).
        var probe = $".dunckops-probe-{Guid.NewGuid():N}";
        try
        {
            await using var body = new MemoryStream("ok"u8.ToArray());
            await store.PutAsync(probe, body, body.Length, "text/plain", ifNoneMatch: true, cancellationToken);
        }
        catch (Exception ex) when (storageConfig.Provider == StorageProvider.Local && ex is UnauthorizedAccessException or IOException)
        {
            throw new InvalidOperationException(LocalizedText.Select(
                "O DunckOps não consegue gravar no volume de backups (/backups). Recrie a stack (docker compose up -d) para aplicar a permissão; num NAS, libere escrita para o uid 1001 no export.",
                "DunckOps cannot write to the backups volume (/backups). Recreate the stack (docker compose up -d) to apply the permission; on a NAS, allow writes for uid 1001 on the export."));
        }
        var found = await store.HeadAsync(probe, cancellationToken);
        await store.DeleteAsync(probe, null, cancellationToken);
        return found is null ? new List<string>() : new List<string> { storageConfig.Bucket };
    }

    public async Task<List<string>> ListBucketFoldersAsync(StorageConfig storageConfig, string bucketName, CancellationToken cancellationToken)
    {
        // S3 can browse any bucket of the account; the other destinations have exactly one container/directory.
        var target = storageConfig.Provider is StorageProvider.Azure or StorageProvider.Sftp or StorageProvider.Local
            ? storageConfig : new StorageConfig
            {
                Provider = storageConfig.Provider, Endpoint = storageConfig.Endpoint, Region = storageConfig.Region, Bucket = bucketName,
                AccessKeySecret = storageConfig.AccessKeySecret, SecretKeySecret = storageConfig.SecretKeySecret
            };
        using var store = ObjectStoreFactory.Create(target, _encryptionService);
        var folders = new HashSet<string>();
        await foreach (var item in store.ListAsync("", cancellationToken))
        {
            var key = item.Key;
            var index = key.IndexOf("/basebackups_005", StringComparison.OrdinalIgnoreCase);
            if (index > 0) folders.Add(key.Substring(0, index));
            else if (key.StartsWith("basebackups_005", StringComparison.OrdinalIgnoreCase)) folders.Add("/");
        }
        return folders.OrderBy(f => f == "/" ? string.Empty : f).ToList();
    }

    public async Task<int> DeleteDatabaseContentAsync(StorageConfig storageConfig, string databaseName, CancellationToken cancellationToken)
    {
        var relativePrefix = WalGStoragePaths.RelativePrefix(storageConfig.Prefix, databaseName).Trim('/');
        if (string.IsNullOrWhiteSpace(relativePrefix))
        {
            throw new InvalidOperationException(LocalizedText.Select("Não é seguro excluir o conteúdo do storage sem um prefixo de banco válido.", "It is not safe to delete storage content without a valid database prefix."));
        }

        if (storageConfig.Provider == StorageProvider.Local)
        {
            var directory = WalGStoragePaths.LocalDirectory(storageConfig.Prefix, databaseName);
            if (!Directory.Exists(directory)) return 0;

            try
            {
                var fileCount = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Count();
                Directory.Delete(directory, recursive: true);
                return fileCount;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException && _dockerAgent != null)
            {
                // PostgreSQL (uid 70) and root runtimes own part of the tree with 0755 folders: remove it as root via the agent.
                await _dockerAgent!.PurgeLocalBackupPathAsync(relativePrefix, cancellationToken);
                return 0;
            }
        }

        using var store = ObjectStoreFactory.Create(storageConfig, _encryptionService);
        return await store.DeletePrefixAsync(relativePrefix + "/", cancellationToken);
    }
}
