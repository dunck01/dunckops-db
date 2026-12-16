using System.Net;

namespace DunckOps.Infrastructure.Storage;

public sealed record StoredObject(string Key, long Size, DateTime? LastModifiedUtc, string? ETag = null);
public sealed record ObjectContent(Stream Content, long Length, string? VersionId = null);

// One backup destination (S3-compatible, Azure Blob, SFTP or local disk/NAS) addressed by keys relative to its bucket,
// container or base directory. Missing objects are null/false, never exceptions; other failures throw ObjectStoreException.
public interface IObjectStore : IDisposable
{
    // ifNoneMatch: write-once; an existing key fails with Conflict and is never overwritten. Returns the version id when the backend has one.
    Task<string?> PutAsync(string key, Stream content, long length, string contentType, bool ifNoneMatch, CancellationToken ct);
    Task<ObjectContent?> OpenReadAsync(string key, string? versionId, CancellationToken ct);
    Task<StoredObject?> HeadAsync(string key, CancellationToken ct);
    IAsyncEnumerable<StoredObject> ListAsync(string prefix, CancellationToken ct);
    Task DeleteAsync(string key, string? versionId, CancellationToken ct);
}

public sealed class ObjectStoreException(HttpStatusCode statusCode, string message, Exception? inner = null) : IOException(message, inner)
{
    public HttpStatusCode StatusCode { get; } = statusCode;
}

public static class ObjectStoreExtensions
{
    public static async Task<bool> ExistsAsync(this IObjectStore store, string key, CancellationToken ct) =>
        await store.HeadAsync(key, ct) is not null;

    public static async Task<int> DeletePrefixAsync(this IObjectStore store, string prefix, CancellationToken ct)
    {
        var keys = new List<string>();
        await foreach (var item in store.ListAsync(prefix, ct)) keys.Add(item.Key);
        foreach (var key in keys) await store.DeleteAsync(key, null, ct);
        return keys.Count;
    }

    public static async Task<byte[]?> ReadSmallAsync(this IObjectStore store, string key, int maxBytes, CancellationToken ct)
    {
        if (await store.OpenReadAsync(key, null, ct) is not { } opened) return null;
        await using var content = opened.Content;
        if (opened.Length < 0 || opened.Length > maxBytes) throw new InvalidDataException("Stored object exceeds the expected size.");
        var bytes = new byte[opened.Length];
        await content.ReadExactlyAsync(bytes, ct);
        return bytes;
    }
}
