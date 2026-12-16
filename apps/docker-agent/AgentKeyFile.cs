using System.Text;

// Optional Linux-only credential source for a future remote-agent installer.
// The installer must create and protect this file before starting the agent.
internal static class AgentKeyFile
{
    internal const string ExpectedPath = "/run/dunckops-agent/agent-key";

    internal static string Read(string path)
    {
        try
        {
            if (!OperatingSystem.IsLinux() || path != ExpectedPath ||
                (File.GetAttributes("/run") & FileAttributes.ReparsePoint) != 0 ||
                (File.GetAttributes("/run/dunckops-agent") & FileAttributes.ReparsePoint) != 0 ||
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException();
            // Reject unexpected objects before opening; the deployment directory must be host-protected.
            if (new FileInfo(path).Length != 44) throw new InvalidOperationException();
            var mode = File.GetUnixFileMode(path);
            var allowed = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            if ((mode & UnixFileMode.UserRead) == 0 || (mode & ~allowed) != 0)
                throw new InvalidOperationException();
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var bytes = new byte[45];
            Span<byte> decoded = stackalloc byte[32];
            try
            {
                var length = 0;
                int count;
                while (length < bytes.Length && (count = file.Read(bytes, length, bytes.Length - length)) > 0)
                    length += count;
                if (length != 44 || bytes.Any(x => x > 127)) throw new InvalidOperationException();
                var key = Encoding.ASCII.GetString(bytes, 0, length);
                if (!Convert.TryFromBase64String(key, decoded, out var written) || written != 32 ||
                    !string.Equals(Convert.ToBase64String(decoded), key, StringComparison.Ordinal))
                    throw new InvalidOperationException();
                return key;
            }
            finally
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes);
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(decoded);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            // Do not expose paths, file content or provider diagnostics through startup logs.
            throw new InvalidOperationException("Agent key file is unavailable or invalid.");
        }
    }
}
