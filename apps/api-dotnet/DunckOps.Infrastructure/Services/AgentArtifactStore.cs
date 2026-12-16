using System.Security.Cryptography;
using DunckOps.Application.Interfaces;
using Microsoft.Extensions.Configuration;

namespace DunckOps.Infrastructure.Services;

public sealed class AgentArtifactStore(IConfiguration configuration) : IAgentArtifactStore
{
    private string Root => configuration["AGENT_ARTIFACT_DIRECTORY"] ?? Path.Combine(Path.GetTempPath(), "dunckops-agent-artifacts");
    private string FilePath(ApprovedAgentRelease release) => Path.Combine(Root, release.ArchiveSha256! + ".tar");
    private void Guard()
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        if (!Path.IsPathFullyQualified(Root)) throw new InvalidOperationException();
        if (!Directory.Exists(Root)) Directory.CreateDirectory(Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        if (File.GetAttributes(Root).HasFlag(FileAttributes.ReparsePoint) ||
            (OperatingSystem.IsLinux() && (File.GetUnixFileMode(Root) & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite | UnixFileMode.OtherRead)) != 0)) throw new InvalidOperationException();
    }
    public async Task<AgentArtifactStatus> StatusAsync(CancellationToken ct)
    {
        var release = AgentReleaseApproval.Resolve(configuration);
        if (release?.ArchiveSha256 == null) return new(false, null, null);
        if (!Directory.Exists(Root)) return new(false, release.ArchiveSha256, release.ArchiveBytes);
        try { await using var stream = await OpenApprovedAsync(release, ct); return new(true, release.ArchiveSha256, stream.Length); }
        catch (Exception) when (!ct.IsCancellationRequested) { return new(false, release.ArchiveSha256, release.ArchiveBytes); }
    }
    public async Task<Stream> OpenApprovedAsync(ApprovedAgentRelease release, CancellationToken ct)
    {
        Guard();
        if (release.ArchiveSha256 == null || release.ArchiveBytes is not (> 0 and <= 2147483648) || release.ExpandedBytes is null || release.ExpandedBytes < release.ArchiveBytes) throw new InvalidOperationException();
        var path = FilePath(release);
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidOperationException();
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            if (stream.Length != release.ArchiveBytes || Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct)) != release.ArchiveSha256) throw new InvalidOperationException();
            stream.Position = 0; return stream;
        }
        catch { await stream.DisposeAsync(); throw; }
    }
    public async Task<AgentArtifactStatus> UploadAsync(Stream input, CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        var release = AgentReleaseApproval.Resolve(configuration) ?? throw new InvalidOperationException();
        if (release.ArchiveSha256 == null || release.ArchiveBytes is not (> 0 and <= 2147483648)) throw new InvalidOperationException();
        Guard();
        var temporary = Path.Combine(Root, ".upload-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using (var output = new FileStream(temporary, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write,
                Share = FileShare.None, Options = FileOptions.Asynchronous, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite }))
            {
                var buffer = new byte[65536]; long total = 0; int read;
                while ((read = await input.ReadAsync(buffer, ct)) != 0)
                {
                    total += read; if (total > release.ArchiveBytes) throw new InvalidOperationException();
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                }
                if (total != release.ArchiveBytes) throw new InvalidOperationException();
                await output.FlushAsync(ct); output.Flush(flushToDisk: true);
            }
            await using (var verify = File.OpenRead(temporary))
                if (Convert.ToHexStringLower(await SHA256.HashDataAsync(verify, ct)) != release.ArchiveSha256) throw new InvalidOperationException();
            if (AgentReleaseApproval.Resolve(configuration) != release) throw new InvalidOperationException();
            if (File.Exists(FilePath(release)) && !(await StatusAsync(ct)).Ready)
                File.Move(FilePath(release), Path.Combine(Root, ".quarantine-" + release.ArchiveSha256 + "-" + Guid.NewGuid().ToString("N")));
            if (!File.Exists(FilePath(release))) File.Move(temporary, FilePath(release));
            return await StatusAsync(ct);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); } // Only this request's unapproved staging file, never an installed artifact.
    }
}
