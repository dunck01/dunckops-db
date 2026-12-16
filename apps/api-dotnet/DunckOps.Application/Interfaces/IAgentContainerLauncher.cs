namespace DunckOps.Application.Interfaces;

public enum AgentContainerLaunchOutcome { Unknown, LaunchedUnverified, Rejected, ImageUnavailable }

public interface IAgentContainerLauncher
{
    bool IsApprovedReleaseConfigured { get; }
    bool IsValidPrivateKey(string privateKey);
    Task<AgentContainerLaunchOutcome> LaunchAsync(string host, int port, string? rootPrivateKey, string? rootPassword,
        string fingerprint, Guid bindingId, Guid agentId, Guid attemptId, CancellationToken cancellationToken,
        AgentAdministrativeExecution? execution = null, ApprovedAgentRelease? expectedRelease = null);
}
