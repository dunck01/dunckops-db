using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

// Agent runs in a Linux image on Fedora and Windows. Anchor each component with openat/O_NOFOLLOW:
// a collection symlink must never redirect a status read into another tenant's files.
internal static class CassandraManifestReader
{
    private const int ReadOnly = 0, DirectoryFlag = 0x10000, NoFollow = 0x20000, CloseOnExec = 0x80000, NonBlocking = 0x800;
    private const int MaximumBytes = 16 * 1024 * 1024;

    public static async Task<byte[]> ReadAsync(string root, Guid companyId, Guid collectionId, CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux() || !Path.IsPathRooted(root)) throw new IOException("manifest_unavailable");
        var directories = new List<SafeFileHandle>();
        try
        {
            var current = Handle(Open(root, ReadOnly | DirectoryFlag | NoFollow | CloseOnExec));
            directories.Add(current);
            foreach (var part in new[] { "cassandra", companyId.ToString("D"), "collections", collectionId.ToString("D") })
            {
                current = Handle(OpenAt(current.DangerousGetHandle().ToInt32(), part, ReadOnly | DirectoryFlag | NoFollow | CloseOnExec));
                directories.Add(current);
            }
            using var file = Handle(OpenAt(current.DangerousGetHandle().ToInt32(), "manifest.json", ReadOnly | NoFollow | CloseOnExec | NonBlocking));
            var length = RandomAccess.GetLength(file);
            if (length is < 1 or > MaximumBytes) throw new IOException("manifest_unavailable");
            using var stream = new FileStream(file, FileAccess.Read, 4096, isAsync: false);
            using var bytes = new MemoryStream();
            var buffer = new byte[8192];
            int count;
            while ((count = await stream.ReadAsync(buffer, ct)) > 0)
            {
                if (bytes.Length + count > MaximumBytes) throw new IOException("manifest_unavailable");
                bytes.Write(buffer, 0, count);
            }
            return bytes.ToArray();
        }
        finally
        {
            foreach (var directory in Enumerable.Reverse(directories)) directory.Dispose();
        }
    }

    private static SafeFileHandle Handle(int fd) => fd < 0 ? throw new IOException("manifest_unavailable") : new((IntPtr)fd, ownsHandle: true);

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int Open(string path, int flags);
    [DllImport("libc", EntryPoint = "openat", SetLastError = true)]
    private static extern int OpenAt(int directory, string path, int flags);
}
