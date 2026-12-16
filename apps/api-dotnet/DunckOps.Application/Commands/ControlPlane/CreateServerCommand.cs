using System.Text.RegularExpressions;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

public record CreateServerCommand(Guid CompanyId, Guid UserId, string Name, string Host, int SshPort, string SshUser,
    [property: System.Text.Json.Serialization.JsonIgnore] string? SshKey,
    [property: System.Text.Json.Serialization.JsonIgnore] string? SshPassword,
    string? ExpectedFingerprint = null, Guid? OperationId = null) : IRequest<CreateServerResult>
{
    public override string ToString() => nameof(CreateServerCommand);
}

public sealed record CreateServerResult(Guid ServerId, Guid OperationId, string BootstrapState);

public sealed class CreateServerCommandHandler(
    IApplicationDbContext context,
    IServerBootstrapDbContext bootstrapContext,
    IAuthorizationService authorization,
    IControlPlaneOrchestrator orchestrator,
    IEncryptionService encryption,
    IMediator mediator) : IRequestHandler<CreateServerCommand, CreateServerResult>
{
    public async Task<CreateServerResult> Handle(CreateServerCommand request, CancellationToken cancellationToken)
    {
        if (!await authorization.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
            throw new ForbiddenException();
        if (request.ExpectedFingerprint is null || !Regex.IsMatch(request.ExpectedFingerprint,
                @"\ASHA256:[A-Za-z0-9+/]{43}\z", RegexOptions.CultureInvariant))
            throw new BusinessException(LocalizedText.Select(
                "Confirme um fingerprint SSH SHA256 válido antes de cadastrar o servidor.",
                "Confirm a valid SHA256 SSH fingerprint before registering the server."), "server.fingerprint_required");
        if (request.OperationId == Guid.Empty)
            throw new BusinessException(LocalizedText.Select("Identificador da operação inválido.", "Invalid operation identifier."),
                "server.bootstrap_invalid_reservation");

        // The nested quota command commits before this handler makes an SSH connection.
        var reservation = await mediator.Send(new ReserveServerBootstrapCommand(request.CompanyId, request.UserId,
            request.OperationId ?? Guid.NewGuid(), request.Name, request.Host, request.SshPort, request.ExpectedFingerprint), cancellationToken);
        var operation = await bootstrapContext.ServerBootstrapOperations.SingleAsync(
            o => o.Id == reservation.OperationId && o.CompanyId == request.CompanyId, cancellationToken);
        if (operation.State != ServerBootstrapState.Reserved)
            return ToResult(operation);

        var access = await ServerBootstrapAccessResolver.ResolveAsync(context, encryption, operation, cancellationToken);
        var publicKey = orchestrator.GetServiceUserPublicKey(access.PrivateKey);
        var attemptId = Guid.NewGuid();
        operation.StartAttempt(attemptId);
        try
        {
            // Optimistic concurrency ensures only one caller can start a reserved operation.
            await bootstrapContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // The enclosing resume audit uses this DbContext too; do not retry a stale update while auditing.
            bootstrapContext.Detach(operation);
            var current = await bootstrapContext.ServerBootstrapOperations.AsNoTracking().SingleOrDefaultAsync(
                o => o.Id == reservation.OperationId && o.CompanyId == request.CompanyId, cancellationToken)
                ?? throw new BusinessException(LocalizedText.Select(
                    "A reserva do servidor foi cancelada antes do início da operação.",
                    "The server reservation was cancelled before the operation started."), "server.bootstrap_reservation_cancelled");
            return ToResult(current);
        }

        try
        {
            var provisioned = await orchestrator.ProvisionServiceUserAsync(operation.Host, operation.SshPort,
                request.SshUser, request.SshKey, request.SshPassword, operation.ExpectedFingerprint, publicKey, operation.Id, attemptId, cancellationToken);
            if (!provisioned.Success || provisioned.HostKeyFingerprint != operation.ExpectedFingerprint)
            {
                if (!provisioned.Success && provisioned.ExecutionDefinitelyNotStarted)
                    operation.MarkNotStarted(attemptId);
                else
                    operation.MarkOutcomeUnknown(attemptId);
                await bootstrapContext.SaveChangesAsync(CancellationToken.None);
                if (provisioned.Error == "not_root")
                    throw new BusinessException(LocalizedText.Select(
                        "O usuário SSH informado não é root. Nada foi alterado no servidor: retome o cadastro com o usuário root (ou cancele a reserva).",
                        "The SSH user is not root. Nothing was changed on the server: resume the registration with the root user (or cancel the reservation)."),
                        "server.bootstrap_not_root");
                return ToResult(operation);
            }

            operation.StartVerification(attemptId);
            await bootstrapContext.SaveChangesAsync(cancellationToken);
            var verified = await orchestrator.VerifyServiceUserBootstrapAsync(operation.Host, operation.SshPort,
                access.Server.SshUser, access.PrivateKey, operation.ExpectedFingerprint, operation.Id, attemptId, cancellationToken);
            if (!verified)
            {
                operation.RequireReconciliation();
                await bootstrapContext.SaveChangesAsync(CancellationToken.None);
                return ToResult(operation);
            }

            operation.Complete(attemptId);
            await bootstrapContext.SaveChangesAsync(cancellationToken);
            // The verified bootstrap proved SSH access with the service user: the server is reachable now.
            await context.Servers.Where(x => x.Id == operation.ServerId && x.CompanyId == operation.CompanyId)
                .ExecuteUpdateAsync(x => x.SetProperty(v => v.Status, HealthStatus.Healthy)
                    .SetProperty(v => v.LastSeenAt, (DateTime?)DateTime.UtcNow), CancellationToken.None);
            return ToResult(operation);
        }
        catch
        {
            // The remote script may still be running. Never release or retry on timeout alone.
            if (operation.State is ServerBootstrapState.Executing or ServerBootstrapState.Verifying)
            {
                try
                {
                    operation.MarkOutcomeUnknown(attemptId);
                    await bootstrapContext.SaveChangesAsync(CancellationToken.None);
                }
                catch { /* Persisted executing/verifying state remains conservative. */ }
            }
            // A failed SaveChanges must not be retried by the enclosing audit pipeline.
            bootstrapContext.Detach(operation);
            throw;
        }
    }

    private static CreateServerResult ToResult(ServerBootstrapOperation operation) =>
        new(operation.ServerId, operation.Id, ServerBootstrapGuard.ToClientState(operation.State));
}
