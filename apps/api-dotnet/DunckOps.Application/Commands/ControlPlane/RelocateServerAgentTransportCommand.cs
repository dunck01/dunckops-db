using System.Net;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

public sealed record RelocateServerAgentTransportCommand(Guid CompanyId, Guid UserId, Guid ServerId,
    string Host, int Port) : IRequest<RelocateServerAgentTransportResult>, IAuditableCommand
{
    public string ActionName => "server.agent.transport.relocate";
    public string EntityType => "ServerAgentBinding";
    public Guid? EntityId => ServerId;
    public object? AuditMetadata => new { ServerId, Host, Port };
    public object? AuditResultMetadata(object? result) => result is RelocateServerAgentTransportResult r ? new { r.Verified, r.TransportRevision } : null;
}
public sealed record RelocateServerAgentTransportResult(bool Verified, string Host, int Port, long TransportRevision);

public sealed class RelocateServerAgentTransportCommandHandler(IApplicationDbContext context,
    IServerBootstrapDbContext bootstrap, IServerAgentDbContext agents, IAuthorizationService authorization,
    IEncryptionService encryption, IServerAgentIdentityProbe probe)
    : IRequestHandler<RelocateServerAgentTransportCommand, RelocateServerAgentTransportResult>
{
    public async Task<RelocateServerAgentTransportResult> Handle(RelocateServerAgentTransportCommand r, CancellationToken ct)
    {
        if (!await authorization.HasRoleAtLeastAsync(r.CompanyId, r.UserId, "admin", ct)) throw new ForbiddenException();
        // Explicit IP only. No DNS rebinding, URL, arbitrary SSH options, or automatic discovery.
        if (!IPAddress.TryParse(r.Host, out var address) || address.ToString() != r.Host ||
            IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) ||
            address.IsIPv6Multicast || r.Port is < 1 or > 65535) throw Unavailable();
        var server = await context.Servers.SingleOrDefaultAsync(x => x.Id == r.ServerId && x.CompanyId == r.CompanyId && x.IsActive, ct)
            ?? throw Unavailable();
        var binding = await agents.ServerAgentBindings.SingleOrDefaultAsync(x => x.CompanyId == r.CompanyId && x.ServerId == r.ServerId &&
            x.IsActive && x.State == "active", ct) ?? throw Unavailable();
        var operations = await bootstrap.ServerBootstrapOperations.AsNoTracking().Where(x => x.CompanyId == r.CompanyId && x.ServerId == r.ServerId)
            .ToListAsync(ct);
        if (operations.Count != 1 || operations[0].State != ServerBootstrapState.Completed) throw Unavailable();
        var op = operations[0];
        var attempt = await agents.ServerAgentPreparationAttempts.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == r.CompanyId &&
            x.ServerId == r.ServerId && x.BindingId == binding.Id && x.IsActive && x.State == "verified", ct) ?? throw Unavailable();
        if (attempt.Host != op.Host || attempt.SshPort != op.SshPort || attempt.SshKeySecretId != op.ServiceKeySecretId ||
            attempt.ExpectedFingerprint != op.ExpectedFingerprint || attempt.SshUser != "db-pitr-agent" ||
            server.Host != (binding.VerifiedTransportHost ?? op.Host) || server.SshPort != (binding.VerifiedTransportPort ?? op.SshPort) ||
            server.SshKeySecretId != op.ServiceKeySecretId || server.HostKeyFingerprint != op.ExpectedFingerprint || server.SshUser != "db-pitr-agent")
            throw Unavailable();
        var secret = await context.Secrets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == op.ServiceKeySecretId && x.CompanyId == r.CompanyId && x.IsActive, ct)
            ?? throw Unavailable();
        var credential = await agents.ServerAgentCredentials.AsNoTracking().SingleOrDefaultAsync(x => x.Id == binding.CredentialId &&
            x.CompanyId == r.CompanyId && x.IsActive, ct) ?? throw Unavailable();
        bool verified;
        try
        {
            verified = await probe.VerifyAsync(r.Host, r.Port, "db-pitr-agent", encryption.Decrypt(secret.EncryptedValue),
                op.ExpectedFingerprint, encryption.Decrypt(credential.EncryptedValue), binding.AgentInstanceId, r.CompanyId,
                r.ServerId, binding.Id, Guid.NewGuid(), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { throw Unavailable(); }
        if (!verified) throw Unavailable();

        // Revalidate every snapshot, then commit catalog + transport attestation together.
        // Conditional updates are executed by a dedicated persistence method under a transaction.
        var changed = await agents.RelocateTransportAsync(server, binding, op, attempt, r.UserId, secret.EncryptedValue,
            credential.EncryptedValue, r.Host, r.Port, ct);
        if (!changed) throw Unavailable();
        return new(true, r.Host, r.Port, binding.TransportRevision + 1);
    }

    private static BusinessException Unavailable() => new(LocalizedText.Select(
        "Não foi possível confirmar a identidade e atualizar o endereço SSH. Nenhum fingerprint novo foi aceito; preserve os recursos.",
        "Unable to verify identity and update the SSH address. No new fingerprint was accepted; preserve resources."), "server_agent.transport_unverified");
}
