using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Infrastructure.Storage;

namespace DunckOps.Infrastructure.Services;

public class S3StorageUsageCalculator : IStorageUsageCalculator
{
    private readonly IEncryptionService _encryptionService;

    public S3StorageUsageCalculator(IEncryptionService encryptionService)
    {
        _encryptionService = encryptionService;
    }

    public async Task<long> GetArchivedStorageBytesAsync(DatabaseInstance database, CancellationToken cancellationToken)
    {
        var storage = database.StorageConfig;
        if (storage is null)
        {
            return 0;
        }

        if (storage.Provider == StorageProvider.Local)
        {
            var root = WalGStoragePaths.LocalDirectory(storage.Prefix, database.Name);
            if (!Directory.Exists(root))
            {
                return 0;
            }

            return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Sum(path => new FileInfo(path).Length);
        }

        if (storage.AccessKeySecret is null ||
            storage.SecretKeySecret is null ||
            string.IsNullOrWhiteSpace(storage.Bucket))
        {
            return 0;
        }

        using var store = ObjectStoreFactory.Create(storage, _encryptionService);
        var basePrefix = NormalizePrefix(storage.Prefix);
        var databasePrefix = JoinPrefix(basePrefix, database.Name);

        var databaseUsage = await ListUsageAsync(store, databasePrefix, cancellationToken);
        if (databaseUsage.ObjectCount > 0)
        {
            return databaseUsage.Bytes;
        }

        if (!string.Equals(databasePrefix, basePrefix, StringComparison.Ordinal))
        {
            var fallbackUsage = await ListUsageAsync(store, basePrefix, cancellationToken);
            return fallbackUsage.Bytes;
        }

        return databaseUsage.Bytes;
    }

    private static async Task<StorageUsage> ListUsageAsync(IObjectStore store, string prefix, CancellationToken cancellationToken)
    {
        long bytes = 0;
        var objectCount = 0;
        await foreach (var item in store.ListAsync(prefix, cancellationToken))
        {
            bytes += item.Size;
            objectCount++;
        }
        return new StorageUsage(bytes, objectCount);
    }

    private static string NormalizePrefix(string? prefix)
    {
        return prefix?.Trim().Trim('/') ?? string.Empty;
    }

    private static string JoinPrefix(params string[] parts)
    {
        return string.Join('/', parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim('/')));
    }

    private record StorageUsage(long Bytes, int ObjectCount);
}
