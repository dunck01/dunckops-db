namespace DunckOps.Application.Interfaces;

// Credentials are passed only to the probe and must not be logged or returned.
public interface IServerAgentIdentityProbe
{
    Task<bool> VerifyAsync(string host, int port, string sshUser, string sshPrivateKey, string fingerprint,
        string agentCredential, Guid agentInstanceId, Guid companyId, Guid serverId, Guid operationId,
        Guid attemptId, CancellationToken cancellationToken);
}
