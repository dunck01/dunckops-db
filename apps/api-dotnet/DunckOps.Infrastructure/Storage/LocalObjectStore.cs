using System.Net;
using System.Runtime.CompilerServices;

namespace DunckOps.Infrastructure.Storage;

// Local disk or NAS mounted under the backups volume. Keys never escape the root.
public sealed class LocalObjectStore(string root) : IObjectStore
{
    private readonly string root = Path.GetFullPath(root);

    public async Task<string?> PutAsync(string key, Stream content, long length, string contentType, bool ifNoneMatch, CancellationToken ct)
    {
        var path = Resolve(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (ifNoneMatch && File.Exists(path)) throw new ObjectStoreException(HttpStatusCode.PreconditionFailed, "Object already exists.");
        // Write to a temporary sibling and move into place: readers never see a partial object.
        var temporary = path + ".partial-" + Guid.NewGuid().ToString("N");
        try
        {
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous))
            {
                await content.CopyToAsync(file, ct);
                await file.FlushAsync(ct);
                file.Flush(flushToDisk: true);
            }
            try { File.Move(temporary, path, overwrite: !ifNoneMatch); }
            catch (IOException) when (ifNoneMatch && File.Exists(path))
            { throw new ObjectStoreException(HttpStatusCode.PreconditionFailed, "Object already exists."); }
            return null;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public Task<ObjectContent?> OpenReadAsync(string key, string? versionId, CancellationToken ct)
    {
        var path = Resolve(key);
        if (!File.Exists(path)) return Task.FromResult<ObjectContent?>(null);
        Stream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous);
        return Task.FromResult<ObjectContent?>(new ObjectContent(stream, stream.Length));
    }

    public Task<StoredObject?> HeadAsync(string key, CancellationToken ct)
    {
        var file = new FileInfo(Resolve(key));
        return Task.FromResult(file.Exists ? new StoredObject(key, file.Length, file.LastWriteTimeUtc) : null);
    }

    public async IAsyncEnumerable<StoredObject> ListAsync(string prefix, [EnumeratorCancellation] CancellationToken ct)
    {
        // The prefix may end in a partial file name: walk its directory and filter by key.
        var directory = Path.GetDirectoryName(Resolve(prefix.Length == 0 ? "x" : prefix + "x"))!;
        if (!Directory.Exists(directory)) yield break;
        foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            if (path.Contains(".partial-", StringComparison.Ordinal)) continue;
            var key = Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');
            if (!key.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var file = new FileInfo(path);
            yield return new StoredObject(key, file.Length, file.LastWriteTimeUtc);
        }
        await Task.CompletedTask;
    }

    public Task DeleteAsync(string key, string? versionId, CancellationToken ct)
    {
        var path = Resolve(key);
        if (File.Exists(path)) File.Delete(path);
        return Task.CompletedTask;
    }

    public void Dispose() { }

    private string Resolve(string key)
    {
        if (string.IsNullOrEmpty(key) || key.StartsWith('/') || key.Contains('\\') || key.Split('/').Any(part => part is ".." or "."))
            throw new ArgumentException("Invalid storage key.");
        var path = Path.GetFullPath(Path.Combine(root, key));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw new ArgumentException("Invalid storage key.");
        return path;
    }
}
