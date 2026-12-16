using System.Net;
using System.Runtime.CompilerServices;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace DunckOps.Infrastructure.Storage;

// SFTP destination pinned to one host key. Keys live under baseDirectory; writes go to a temporary name and are
// renamed into place (SFTP rename never overwrites), so readers never see partial objects.
public sealed class SftpObjectStore : IObjectStore
{
    private readonly SftpClient client;
    private readonly string baseDirectory;
    private readonly SemaphoreSlim gate = new(1, 1);

    public SftpObjectStore(string host, int port, string user, string secret, string hostKeyFingerprint, string baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(hostKeyFingerprint) || !hostKeyFingerprint.StartsWith("SHA256:", StringComparison.Ordinal))
            throw new ObjectStoreException(HttpStatusCode.BadRequest, "SFTP host key fingerprint is required.");
        this.baseDirectory = "/" + baseDirectory.Trim().Trim('/');
        AuthenticationMethod auth = secret.Contains("PRIVATE KEY", StringComparison.Ordinal)
            ? new PrivateKeyAuthenticationMethod(user, new PrivateKeyFile(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(secret))))
            : new PasswordAuthenticationMethod(user, secret);
        client = new SftpClient(new ConnectionInfo(host, port, user, auth) { Timeout = TimeSpan.FromSeconds(30) });
        client.HostKeyReceived += (_, e) => e.CanTrust = string.Equals("SHA256:" + e.FingerPrintSHA256, hostKeyFingerprint, StringComparison.Ordinal);
    }

    public Task<string?> PutAsync(string key, Stream content, long length, string contentType, bool ifNoneMatch, CancellationToken ct) => Run(() =>
    {
        var path = Resolve(key);
        EnsureDirectory(path[..path.LastIndexOf('/')]);
        if (client.Exists(path))
        {
            if (ifNoneMatch) throw new ObjectStoreException(HttpStatusCode.PreconditionFailed, "Object already exists.");
            client.DeleteFile(path);
        }
        var temporary = path + ".partial-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var remote = client.Open(temporary, FileMode.CreateNew, FileAccess.Write)) content.CopyTo(remote);
            try { client.RenameFile(temporary, path); }
            catch (SshException) when (client.Exists(path)) { throw new ObjectStoreException(HttpStatusCode.PreconditionFailed, "Object already exists."); }
            return (string?)null;
        }
        finally { try { if (client.Exists(temporary)) client.DeleteFile(temporary); } catch (SshException) { } }
    }, ct);

    public Task<ObjectContent?> OpenReadAsync(string key, string? versionId, CancellationToken ct) => Run(() =>
    {
        var path = Resolve(key);
        if (!client.Exists(path)) return (ObjectContent?)null;
        // Buffer to a private temporary file so the shared SFTP session is free while the caller reads.
        var spool = new FileStream(Path.Combine(Path.GetTempPath(), "dunckops-sftp-" + Guid.NewGuid().ToString("N")), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
        client.DownloadFile(path, spool);
        spool.Position = 0;
        return new ObjectContent(spool, spool.Length);
    }, ct);

    public Task<StoredObject?> HeadAsync(string key, CancellationToken ct) => Run(() =>
    {
        var path = Resolve(key);
        if (!client.Exists(path)) return null;
        var attributes = client.GetAttributes(path);
        return attributes.IsRegularFile ? new StoredObject(key, attributes.Size, attributes.LastWriteTimeUtc) : null;
    }, ct);

    public async IAsyncEnumerable<StoredObject> ListAsync(string prefix, [EnumeratorCancellation] CancellationToken ct)
    {
        var start = prefix.Contains('/') ? prefix[..prefix.LastIndexOf('/')] : "";
        var found = await Run(() =>
        {
            var items = new List<StoredObject>();
            var root = start.Length == 0 ? baseDirectory : Resolve(start);
            if (!client.Exists(root)) return items;
            var pending = new Stack<string>([root]);
            while (pending.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                foreach (ISftpFile entry in client.ListDirectory(pending.Pop()))
                {
                    if (entry.Name is "." or "..") continue;
                    if (entry.IsDirectory) { pending.Push(entry.FullName); continue; }
                    if (!entry.IsRegularFile || entry.Name.Contains(".partial-", StringComparison.Ordinal)) continue;
                    var key = entry.FullName[(baseDirectory.Length + 1)..];
                    if (key.StartsWith(prefix, StringComparison.Ordinal)) items.Add(new StoredObject(key, entry.Length, entry.LastWriteTimeUtc));
                }
            }
            return items;
        }, ct);
        foreach (var item in found) yield return item;
    }

    public Task DeleteAsync(string key, string? versionId, CancellationToken ct) => Run(() =>
    {
        var path = Resolve(key);
        if (client.Exists(path)) client.DeleteFile(path);
        return true;
    }, ct);

    public void Dispose()
    {
        if (client.IsConnected) client.Disconnect();
        client.Dispose();
        gate.Dispose();
    }

    private async Task<T> Run<T>(Func<T> action, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            return await Task.Run(() =>
            {
                try
                {
                    if (!client.IsConnected) client.Connect();
                    return action();
                }
                catch (SshConnectionException ex) { throw new ObjectStoreException(HttpStatusCode.ServiceUnavailable, "SFTP connection failed.", ex); }
                catch (SshAuthenticationException ex) { throw new ObjectStoreException(HttpStatusCode.Forbidden, "SFTP authentication failed.", ex); }
                catch (SftpPermissionDeniedException ex) { throw new ObjectStoreException(HttpStatusCode.Forbidden, "SFTP permission denied.", ex); }
                catch (SshException ex) { throw new ObjectStoreException(HttpStatusCode.BadGateway, "SFTP storage operation failed.", ex); }
            }, ct);
        }
        finally { gate.Release(); }
    }

    private void EnsureDirectory(string directory)
    {
        var current = "";
        foreach (var part in directory.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            current += "/" + part;
            if (!client.Exists(current)) client.CreateDirectory(current);
        }
    }

    private string Resolve(string key)
    {
        if (string.IsNullOrEmpty(key) || key.StartsWith('/') || key.Contains('\\') || key.Split('/').Any(part => part is ".." or "."))
            throw new ArgumentException("Invalid storage key.");
        return baseDirectory.TrimEnd('/') + "/" + key;
    }
}
