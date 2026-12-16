using System.Security.Cryptography;
using System.Text.RegularExpressions;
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

// Internal reservation only: no remote side effects, activation or endpoint.
public sealed record ReserveServerAgentCommand(Guid CompanyId, Guid UserId, Guid ServerId, Guid OperationId)
    : IRequest<ServerAgentReservation>, IAuditableCommand
{
    public string ActionName => "server.agent.reserve";
    public string EntityType => "ServerAgentBinding";
    public Guid? EntityId => OperationId;
    public object? AuditMetadata => new { ServerId, OperationId };
    public object? AuditResultMetadata(object? response) => response is ServerAgentReservation result
        ? new { result.State } : null;
}

public sealed record ServerAgentReservation(Guid BindingId, string State);

public sealed class ReserveServerAgentCommandHandler(
    IApplicationDbContext context,
    IServerBootstrapDbContext bootstrapContext,
    IServerAgentDbContext agentContext,
    IAuthorizationService authorization,
    IEncryptionService encryption) : IRequestHandler<ReserveServerAgentCommand, ServerAgentReservation>
{
    public async Task<ServerAgentReservation> Handle(ReserveServerAgentCommand request, CancellationToken cancellationToken)
    {
        if (!await authorization.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
            throw new ForbiddenException();
        if (request.CompanyId == Guid.Empty || request.UserId == Guid.Empty || request.ServerId == Guid.Empty || request.OperationId == Guid.Empty)
            throw new BusinessException(LocalizedText.Select("Dados da reserva do agente inválidos.", "Invalid agent reservation data."), "server.agent_invalid_reservation");

        var server = await context.Servers.AsNoTracking().SingleOrDefaultAsync(
            x => x.CompanyId == request.CompanyId && x.Id == request.ServerId && x.IsActive, cancellationToken)
            ?? throw new NotFoundException(LocalizedText.Select("Servidor não encontrado.", "Server not found."));
        await ServerBootstrapGuard.EnsureResolvedAsync(bootstrapContext, request.CompanyId, request.ServerId, cancellationToken);

        // Legacy server records alone do not prove access or identity.
        if (server.SshKeySecretId == null || server.HostKeyFingerprint == null ||
            !Regex.IsMatch(server.HostKeyFingerprint, @"\ASHA256:[A-Za-z0-9+/]{43}\z", RegexOptions.CultureInvariant) ||
            !await bootstrapContext.ServerBootstrapOperations.AsNoTracking().AnyAsync(x =>
                x.CompanyId == request.CompanyId && x.ServerId == request.ServerId && x.State == ServerBootstrapState.Completed &&
                x.ServiceKeySecretId == server.SshKeySecretId && x.Host == server.Host && x.SshPort == server.SshPort &&
                x.ExpectedFingerprint == server.HostKeyFingerprint, cancellationToken))
            throw new BusinessException(LocalizedText.Select(
                "O acesso SSH deste servidor precisa ser verificado antes da reserva do agente.",
                "This server's SSH access must be verified before reserving an agent."), "server.agent_ssh_unverified");

        var existing = await agentContext.ServerAgentBindings.AsNoTracking().SingleOrDefaultAsync(
            x => x.Id == request.OperationId && x.CompanyId == request.CompanyId, cancellationToken);
        if (existing != null)
        {
            if (existing.ServerId != request.ServerId || existing.State != "pending")
                throw Conflict();
            return new ServerAgentReservation(existing.Id, existing.State);
        }

        // A revoked installation retains remote controls/keys. A new ID is not a transfer-of-management protocol.
        if (await agentContext.ServerAgentBindings.AsNoTracking().AnyAsync(x =>
            x.CompanyId == request.CompanyId && x.ServerId == request.ServerId, cancellationToken))
            throw Conflict();

        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var credential = ServerAgentCredential.CreateEncrypted(request.CompanyId, encryption.Encrypt(secret));
        var binding = ServerAgentBinding.Reserve(request.CompanyId, request.ServerId, Guid.NewGuid(), credential.Id, request.OperationId);
        agentContext.ServerAgentCredentials.Add(credential);
        agentContext.ServerAgentBindings.Add(binding);
        // One SaveChanges transaction: never persist a binding without its credential.
        try
        {
            await agentContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (agentContext.IsUniqueViolation(exception))
        {
            agentContext.DetachReservation(binding, credential);
            var winner = await agentContext.ServerAgentBindings.AsNoTracking().SingleOrDefaultAsync(
                x => x.Id == request.OperationId && x.CompanyId == request.CompanyId, cancellationToken);
            if (winner != null && winner.ServerId == request.ServerId && winner.State == "pending")
                return new ServerAgentReservation(winner.Id, winner.State);
            throw Conflict();
        }
        catch
        {
            // Audit shares the context; it must not retry a failed reservation implicitly.
            agentContext.DetachReservation(binding, credential);
            throw;
        }
        return new ServerAgentReservation(binding.Id, binding.State);
    }

    private static BusinessException Conflict() => new(LocalizedText.Select(
        "Já existe uma reserva de agente incompatível para este servidor.",
        "An incompatible agent reservation already exists for this server."), "server.agent_reservation_conflict");
}
