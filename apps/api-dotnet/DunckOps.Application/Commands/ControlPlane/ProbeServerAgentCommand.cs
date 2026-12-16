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

// Internal, read-only observation. A successful response is not activation or routing authorization.
public sealed record ProbeServerAgentCommand(Guid CompanyId, Guid UserId, Guid ServerId, Guid BindingId)
    : IRequest<ProbeServerAgentResult>, IAuditableCommand
{
    public string ActionName => "server.agent.probe";
    public string EntityType => "ServerAgentBinding";
    public Guid? EntityId => BindingId;
    public object? AuditMetadata => new { ServerId, BindingId };
    public object? AuditResultMetadata(object? response) => response is ProbeServerAgentResult result
        ? new { result.Verified } : null;
}

public sealed record ProbeServerAgentResult(bool Verified);

public sealed class ProbeServerAgentCommandHandler(IApplicationDbContext context,
    IServerBootstrapDbContext bootstrapContext, IServerAgentDbContext agentContext,
    IAuthorizationService authorization, IEncryptionService encryption, IServerAgentIdentityProbe probe)
    : IRequestHandler<ProbeServerAgentCommand, ProbeServerAgentResult>
{
    public async Task<ProbeServerAgentResult> Handle(ProbeServerAgentCommand request, CancellationToken cancellationToken)
    {
        if (!await authorization.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
            throw new ForbiddenException();
        if (request.CompanyId == Guid.Empty || request.UserId == Guid.Empty || request.ServerId == Guid.Empty || request.BindingId == Guid.Empty)
            throw new BusinessException(LocalizedText.Select("Dados da verificação do agente inválidos.", "Invalid agent verification data."), "server.agent_invalid_probe");

        var server = await context.Servers.AsNoTracking().SingleOrDefaultAsync(x =>
            x.CompanyId == request.CompanyId && x.Id == request.ServerId && x.IsActive, cancellationToken)
            ?? throw new NotFoundException(LocalizedText.Select("Servidor não encontrado.", "Server not found."));
        var binding = await agentContext.ServerAgentBindings.AsNoTracking().SingleOrDefaultAsync(x =>
            x.CompanyId == request.CompanyId && x.ServerId == request.ServerId && x.Id == request.BindingId && x.State == "pending" && x.IsActive,
            cancellationToken) ?? throw Unavailable();
        await ServerBootstrapGuard.EnsureResolvedAsync(bootstrapContext, request.CompanyId, request.ServerId, cancellationToken);
        if (!await HasVerifiedBootstrap(server, request.CompanyId, cancellationToken)) throw Unavailable();

        var sshSecret = await context.Secrets.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == request.CompanyId &&
            x.Id == server.SshKeySecretId && x.IsActive, cancellationToken) ?? throw Unavailable();
        var agentSecret = await agentContext.ServerAgentCredentials.AsNoTracking().SingleOrDefaultAsync(x =>
            x.CompanyId == request.CompanyId && x.Id == binding.CredentialId && x.IsActive, cancellationToken) ?? throw Unavailable();
        var verified = await probe.VerifyAsync(server.Host, server.SshPort, server.SshUser,
            encryption.Decrypt(sshSecret.EncryptedValue), server.HostKeyFingerprint!, encryption.Decrypt(agentSecret.EncryptedValue),
            binding.AgentInstanceId, request.CompanyId, server.Id, binding.Id, Guid.NewGuid(), cancellationToken);

        // The observation is discarded if catalog state changed during the network call.
        if (!verified || !await agentContext.ServerAgentBindings.AsNoTracking().AnyAsync(x => x.Id == binding.Id &&
                x.CompanyId == request.CompanyId && x.ServerId == server.Id && x.State == "pending" && x.IsActive &&
                x.Revision == binding.Revision && x.AgentInstanceId == binding.AgentInstanceId && x.CredentialId == binding.CredentialId, cancellationToken) ||
            !await context.Servers.AsNoTracking().AnyAsync(x => x.Id == server.Id && x.CompanyId == request.CompanyId && x.IsActive &&
                x.Host == server.Host && x.SshPort == server.SshPort && x.SshUser == server.SshUser &&
                x.SshKeySecretId == server.SshKeySecretId && x.HostKeyFingerprint == server.HostKeyFingerprint, cancellationToken) ||
            !await context.Secrets.AsNoTracking().AnyAsync(x => x.Id == sshSecret.Id && x.CompanyId == request.CompanyId &&
                x.IsActive && x.EncryptedValue == sshSecret.EncryptedValue, cancellationToken) ||
            !await agentContext.ServerAgentCredentials.AsNoTracking().AnyAsync(x => x.Id == agentSecret.Id &&
                x.CompanyId == request.CompanyId && x.IsActive && x.EncryptedValue == agentSecret.EncryptedValue, cancellationToken))
            return new ProbeServerAgentResult(false);
        await ServerBootstrapGuard.EnsureResolvedAsync(bootstrapContext, request.CompanyId, request.ServerId, cancellationToken);
        return new ProbeServerAgentResult(await HasVerifiedBootstrap(server, request.CompanyId, cancellationToken));
    }

    private Task<bool> HasVerifiedBootstrap(Server server, Guid companyId, CancellationToken cancellationToken) =>
        server.SshUser == "db-pitr-agent" && server.SshKeySecretId.HasValue && !string.IsNullOrWhiteSpace(server.HostKeyFingerprint)
            ? bootstrapContext.ServerBootstrapOperations.AsNoTracking().AnyAsync(x => x.CompanyId == companyId &&
                x.ServerId == server.Id && x.State == ServerBootstrapState.Completed && x.ServiceKeySecretId == server.SshKeySecretId &&
                x.Host == server.Host && x.SshPort == server.SshPort && x.ExpectedFingerprint == server.HostKeyFingerprint, cancellationToken)
            : Task.FromResult(false);

    private static BusinessException Unavailable() => new(LocalizedText.Select(
        "Não foi possível verificar a identidade do agente para este servidor.",
        "Unable to verify agent identity for this server."), "server.agent_probe_unavailable");
}
