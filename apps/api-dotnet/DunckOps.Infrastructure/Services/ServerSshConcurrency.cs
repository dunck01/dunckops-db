namespace DunckOps.Infrastructure.Services;

// Hosts waiting for their own slot never consume a global tunnel slot.
// Entries exist only while callers hold/wait for a lease, bounded by the request population.
internal static class ServerSshConcurrency
{
    private sealed class Host { internal readonly SemaphoreSlim Gate = new(2, 2); internal int References; }
    private static readonly Dictionary<string, Host> Hosts = new(StringComparer.Ordinal);
    private static readonly SemaphoreSlim Global = new(8, 8);
    public static async Task<IDisposable> AcquireAsync(string host, CancellationToken ct)
    {
        Host entry;
        lock (Hosts)
        {
            if (!Hosts.TryGetValue(host, out entry!)) { entry = new(); Hosts.Add(host, entry); }
            entry.References++;
        }
        var hostHeld = false;
        try
        {
            await entry.Gate.WaitAsync(ct); hostHeld = true;
            await Global.WaitAsync(ct);
            return new Lease(host, entry);
        }
        catch
        {
            if (hostHeld) entry.Gate.Release();
            Dereference(host, entry); throw;
        }
    }
    private static void Dereference(string key, Host host)
    {
        lock (Hosts)
        {
            if (--host.References == 0) { Hosts.Remove(key); host.Gate.Dispose(); }
        }
    }
    private sealed class Lease(string key, Host host) : IDisposable
    {
        private int disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            Global.Release(); host.Gate.Release(); Dereference(key, host);
        }
    }
}
