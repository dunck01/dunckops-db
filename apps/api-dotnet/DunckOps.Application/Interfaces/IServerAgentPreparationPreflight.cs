namespace DunckOps.Application.Interfaces;

public enum AgentDockerPreflightStatus { Unavailable, DockerMissing, DockerUnreachable, DockerReady }

public enum ServerRuntimeInstallOutcome { Unknown, Installed, Unsupported }

public interface IServerRuntimeInstaller
{
    Task<ServerRuntimeInstallOutcome> InstallDockerRuntimeAsync(string host, int port, string rootPrivateKey,
        string fingerprint, CancellationToken cancellationToken, AgentAdministrativeExecution? execution = null,
        Guid? bindingId = null, Guid? agentId = null, Guid? attemptId = null);
}

// A read-only observation, not permission to install or evidence of agent identity.
public interface IServerAgentPreparationPreflight
{
    Task<AgentDockerPreflightStatus> InspectAsync(string host, int port, string user, string privateKey,
        string fingerprint, CancellationToken cancellationToken);
}
