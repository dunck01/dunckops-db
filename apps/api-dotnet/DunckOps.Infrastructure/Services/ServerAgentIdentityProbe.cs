using DunckOps.Application.Interfaces;

namespace DunckOps.Infrastructure.Services;

public sealed class ServerAgentIdentityProbe : IServerAgentIdentityProbe
{
    public Task<bool> VerifyAsync(string host, int port, string sshUser, string sshPrivateKey, string fingerprint,
        string agentCredential, Guid agentInstanceId, Guid companyId, Guid serverId, Guid operationId,
        Guid attemptId, CancellationToken cancellationToken)
    {
        var challenge = AgentIdentityChallengeVerifier.Create(companyId, serverId, operationId, attemptId);
        return AgentIdentitySshProbe.VerifyAsync(host, port, sshUser, sshPrivateKey, fingerprint,
            agentCredential, agentInstanceId, challenge, cancellationToken);
    }
}
