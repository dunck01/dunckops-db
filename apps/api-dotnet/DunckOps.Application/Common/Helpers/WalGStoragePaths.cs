using System.IO;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;

namespace DunckOps.Application.Common.Helpers;

public static class WalGStoragePaths
{
    public const string LocalRoot = "/backups";

    public static string RelativePrefix(string? storagePrefix, string databaseName)
    {
        var prefix = storagePrefix?.Trim().Trim('/') ?? string.Empty;
        var folder = databaseName.Trim().Trim('/');
        return string.IsNullOrEmpty(prefix) ? folder : $"{prefix}/{folder}";
    }

    public static string FilePrefix(string? storagePrefix, string databaseName)
        => $"{LocalRoot}/{RelativePrefix(storagePrefix, databaseName)}";

    public static string S3Prefix(string? bucket, string? storagePrefix, string databaseName)
        => $"s3://{bucket}/{RelativePrefix(storagePrefix, databaseName)}";

    public static string LocalDirectory(string? storagePrefix, string databaseName)
        => Path.Combine(LocalRoot, RelativePrefix(storagePrefix, databaseName).Replace('/', Path.DirectorySeparatorChar));

    public static bool IsLocal(StorageConfig? storage)
        => storage?.Provider == StorageProvider.Local;
}
