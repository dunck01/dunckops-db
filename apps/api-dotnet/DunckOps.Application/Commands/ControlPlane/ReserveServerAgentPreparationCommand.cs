using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using System.Text.RegularExpressions;

namespace DunckOps.Application.Commands.ControlPlane;

// Reservation only; no SSH, credential transmission, dispatch or public endpoint.
public sealed record ReserveServerAgentPreparationCommand(Guid CompanyId, Guid UserId, Guid ServerId,
    Guid BindingId, Guid AttemptId) : IRequest<ServerAgentPreparationReservation>, IAuditableCommand
{
    public string ActionName => "server.agent.preparation.reserve";
    public string EntityType => "ServerAgentPreparationAttempt";
    public Guid? EntityId => AttemptId;
    public object? AuditMetadata => new { ServerId, BindingId, AttemptId };
    public object? AuditResultMetadata(object? response) => response is ServerAgentPreparationReservation result
        ? new { result.State } : null;
}

public sealed record ServerAgentPreparationReservation(Guid AttemptId, string State);

public sealed class ReserveServerAgentPreparationCommandHandler(IApplicationDbContext context,
    IServerBootstrapDbContext bootstrapContext, IServerAgentDbContext agentContext,
    IAuthorizationService authorization) : IRequestHandler<ReserveServerAgentPreparationCommand, ServerAgentPreparationReservation>
{
    public async Task<ServerAgentPreparationReservation> Handle(ReserveServerAgentPreparationCommand request, CancellationToken cancellationToken)
    {
        if (!await authorization.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
            throw new ForbiddenException();
        if (request.CompanyId == Guid.Empty || request.UserId == Guid.Empty || request.ServerId == Guid.Empty ||
            request.BindingId == Guid.Empty || request.AttemptId == Guid.Empty)
            throw new BusinessException(LocalizedText.Select("Dados da preparação do agente inválidos.", "Invalid agent preparation data."),
                "server.agent_preparation_invalid");

        var prior = await agentContext.ServerAgentPreparationAttempts.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == request.AttemptId && x.CompanyId == request.CompanyId, cancellationToken);
        if (prior != null) return Existing(prior, request);

        var server = await context.Servers.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == request.ServerId && x.CompanyId == request.CompanyId && x.IsActive, cancellationToken)
            ?? throw new NotFoundException(LocalizedText.Select("Servidor não encontrado.", "Server not found."));
        var binding = await agentContext.ServerAgentBindings.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == request.BindingId && x.CompanyId == request.CompanyId && x.ServerId == request.ServerId &&
            x.State == "pending" && x.IsActive, cancellationToken) ?? throw Unavailable();
        await ServerBootstrapGuard.EnsureResolvedAsync(bootstrapContext, request.CompanyId, request.ServerId, cancellationToken);
        if (server.SshUser != "db-pitr-agent" || server.SshKeySecretId is not { } sshKeyId ||
            server.HostKeyFingerprint is null || !Regex.IsMatch(server.HostKeyFingerprint,
                @"\ASHA256:[A-Za-z0-9+/]{43}\z", RegexOptions.CultureInvariant) ||
            !await bootstrapContext.ServerBootstrapOperations.AsNoTracking().AnyAsync(x =>
                x.CompanyId == request.CompanyId && x.ServerId == server.Id && x.State == ServerBootstrapState.Completed &&
                x.ServiceKeySecretId == sshKeyId && x.Host == server.Host && x.SshPort == server.SshPort &&
                x.ExpectedFingerprint == server.HostKeyFingerprint, cancellationToken) ||
            !await context.Secrets.AsNoTracking().AnyAsync(x => x.Id == sshKeyId &&
                x.CompanyId == request.CompanyId && x.IsActive, cancellationToken) ||
            !await agentContext.ServerAgentCredentials.AsNoTracking().AnyAsync(x => x.Id == binding.CredentialId &&
                x.CompanyId == request.CompanyId && x.IsActive, cancellationToken))
            throw Unavailable();

        if (await agentContext.ServerAgentPreparationAttempts.AsNoTracking().AnyAsync(x => x.BindingId == binding.Id, cancellationToken))
            throw Conflict();
        var attempt = ServerAgentPreparationAttempt.Reserve(request.AttemptId, request.CompanyId, server.Id,
            binding.Id, request.UserId, sshKeyId, server.Host, server.SshPort, server.SshUser, server.HostKeyFingerprint);
        agentContext.ServerAgentPreparationAttempts.Add(attempt);
        try { await agentContext.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException exception) when (agentContext.IsUniqueViolation(exception))
        {
            agentContext.DetachAttempt(attempt);
            var winner = await agentContext.ServerAgentPreparationAttempts.AsNoTracking().SingleOrDefaultAsync(x =>
                x.Id == request.AttemptId && x.CompanyId == request.CompanyId, cancellationToken);
            if (winner != null) return Existing(winner, request);
            throw Conflict();
        }
        catch
        {
            // Prevent the enclosing audit pipeline from retrying a failed write.
            agentContext.DetachAttempt(attempt);
            throw;
        }
        return new ServerAgentPreparationReservation(attempt.Id, attempt.State);
    }

    private static ServerAgentPreparationReservation Existing(ServerAgentPreparationAttempt attempt, ReserveServerAgentPreparationCommand request)
    {
        if (attempt.ServerId != request.ServerId || attempt.BindingId != request.BindingId || attempt.RequestedByUserId != request.UserId)
            throw Conflict();
        return new ServerAgentPreparationReservation(attempt.Id, attempt.State);
    }

    private static BusinessException Unavailable() => new(LocalizedText.Select(
        "O servidor ou o vínculo do agente não está pronto para preparação.",
        "The server or agent binding is not ready for preparation."), "server.agent_preparation_unavailable");

    private static BusinessException Conflict() => new(LocalizedText.Select(
        "Já existe uma tentativa de preparação incompatível para este agente.",
        "An incompatible preparation attempt already exists for this agent."), "server.agent_preparation_conflict");
}
