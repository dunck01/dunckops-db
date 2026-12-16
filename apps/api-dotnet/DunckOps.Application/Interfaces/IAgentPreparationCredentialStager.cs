namespace DunckOps.Application.Interfaces;

public enum AgentCredentialStageOutcome { Unknown, Staged, Rejected }

public interface IAgentPreparationCredentialStager
{
    Task<AgentCredentialStageOutcome> StageAsync(string host, int port, string? rootPrivateKey, string? rootPassword,
        string fingerprint, Guid bindingId, Guid agentId, Guid attemptId, string agentCredential, CancellationToken cancellationToken, AgentAdministrativeExecution? execution = null);
}
