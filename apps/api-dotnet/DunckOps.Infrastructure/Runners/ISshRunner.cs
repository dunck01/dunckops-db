using DunckOps.Application.Interfaces;

namespace DunckOps.Infrastructure.Runners;

public interface ISshRunner
{
    Task<RunnerResult> RunCommandAsync(string host, int port, string username, string? privateKey, string? password, string command, string? expectedFingerprint, CancellationToken cancellationToken, TimeSpan? timeout = null);
    Task<RunnerResult> UploadAndExecuteScriptAsync(string host, int port, string username, string? privateKey, string? password, string scriptContent, string? expectedFingerprint, CancellationToken cancellationToken, TimeSpan? timeout = null);
}
