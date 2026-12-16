using System.Collections.Generic;
using System.IO;
using System.Linq;
using DunckOps.Application.Common.Helpers;
using DunckOps.Domain;

namespace DunckOps.Infrastructure.Services;

internal sealed record StoredWalObject(string Key, DateTime LastModified, long Size, string? LocalPath, string? ETag);

internal static class LocalWalFileCatalog
{
    public static IReadOnlyList<StoredWalObject> List(string? storagePrefix, string databaseName)
    {
        var root = WalGStoragePaths.LocalDirectory(storagePrefix, databaseName);
        if (!Directory.Exists(root))
        {
            return [];
        }

        var files = new List<StoredWalObject>();
        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            var key = string.Join('/', new[] { WalGStoragePaths.RelativePrefix(storagePrefix, databaseName), relative }
                .Where(part => !string.IsNullOrWhiteSpace(part)));
            var relativeParts = relative.Split('/');
            if (relativeParts.Length != 2 ||
                !relativeParts[0].StartsWith("wal_", StringComparison.OrdinalIgnoreCase) ||
                !WalSegmentSequence.TryParseObjectKey(key, out _, out _, out _))
            {
                continue;
            }

            var info = new FileInfo(path);
            files.Add(new StoredWalObject(key, info.LastWriteTimeUtc, info.Length, path, null));
        }

        return files;
    }

    public static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        using var sha256 = System.Security.Cryptography.SHA256.Create();
        var hash = await sha256.ComputeHashAsync(stream, cancellationToken);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
