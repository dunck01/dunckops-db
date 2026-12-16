using System.Text.Json;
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

public sealed record RecoverServerBootstrapCommand(Guid CompanyId, Guid UserId, Guid ServerId, Guid OperationId, string SshUser,
    [property: System.Text.Json.Serialization.JsonIgnore] string? SshKey,
    [property: System.Text.Json.Serialization.JsonIgnore] string? SshPassword)
    : IRequest<RecoverServerBootstrapResult>, IAuditableCommand
{
    public string ActionName => "server.bootstrap.recover";
    public string EntityType => "ServerBootstrapOperation";
    public Guid? EntityId => OperationId;
    public object? AuditMetadata => new { ServerId, OperationId };
    public object? AuditResultMetadata(object? response) => response is RecoverServerBootstrapResult result
        ? new { result.State, result.Outcome } : null;
    public override string ToString() => nameof(RecoverServerBootstrapCommand);
}

public sealed record RecoverServerBootstrapResult(string State, string Outcome);

public sealed class RecoverServerBootstrapCommandHandler(
    IApplicationDbContext context,
    IServerBootstrapDbContext bootstrapContext,
    IAuthorizationService authorization,
    IEncryptionService encryption,
    IControlPlaneOrchestrator orchestrator) : IRequestHandler<RecoverServerBootstrapCommand, RecoverServerBootstrapResult>
{
    public async Task<RecoverServerBootstrapResult> Handle(RecoverServerBootstrapCommand request, CancellationToken cancellationToken)
    {
        if (!await authorization.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
            throw new ForbiddenException();
        if (string.IsNullOrWhiteSpace(request.SshUser) || request.SshUser.Length > 100 || request.SshUser.Any(char.IsControl) ||
            request.SshKey?.Length > 10000 || request.SshPassword?.Length > 500)
            throw new BusinessException(LocalizedText.Select("Dados de acesso SSH inválidos.", "Invalid SSH access details."),
                "server.bootstrap_invalid_access");

        var operation = await bootstrapContext.ServerBootstrapOperations.AsNoTracking().SingleOrDefaultAsync(o =>
            o.Id == request.OperationId && o.CompanyId == request.CompanyId && o.ServerId == request.ServerId, cancellationToken)
            ?? throw new NotFoundException(LocalizedText.Select("Operação de cadastro não encontrada.", "Registration operation not found."),
                "server.bootstrap_operation_not_found");
        if (operation.RequestedByUserId != request.UserId)
            throw new ForbiddenException(LocalizedText.Select(
                "Somente o solicitante original pode retomar ou recuperar esta reserva.",
                "Only the original requester can resume or recover this reservation."), "server.bootstrap_requester_required");
        if (operation.State is not (ServerBootstrapState.Executing or ServerBootstrapState.Verifying or
                ServerBootstrapState.OutcomeUnknown or ServerBootstrapState.ReconciliationRequired))
            return Result(operation.State, "state_changed");
        if (!operation.AttemptId.HasValue || operation.GuardedAttemptId != operation.AttemptId)
            return Result(operation.State, "legacy_unverifiable");

        var access = await ServerBootstrapAccessResolver.ResolveAsync(context, encryption, operation, cancellationToken);
        var attemptId = operation.AttemptId.Value;
        var publicKey = orchestrator.GetServiceUserPublicKey(access.PrivateKey);

        // Persist the authorized intent before changing the remote fence. No credentials are included.
        context.AuditLogs.Add(new AuditLog
        {
            CompanyId = request.CompanyId,
            UserId = request.UserId,
            EntityId = operation.Id,
            EntityType = "ServerBootstrapOperation",
            Action = "server.bootstrap.recovery_requested",
            Metadata = JsonSerializer.Serialize(new { request.ServerId, request.OperationId, AttemptId = attemptId })
        });
        await context.SaveChangesAsync(cancellationToken);

        var observation = await orchestrator.FenceServiceUserBootstrapAsync(operation.Host, operation.SshPort,
            request.SshUser, request.SshKey, request.SshPassword, operation.ExpectedFingerprint, publicKey,
            operation.Id, attemptId, cancellationToken);
        if (observation is not (BootstrapRecoveryObservation.NeverStartedClean or BootstrapRecoveryObservation.StoppedClean or
                BootstrapRecoveryObservation.RebootedClean))
            return Result(operation.State, ToOutcome(observation));

        var previousRevision = operation.Revision;
        var previousState = operation.State;
        operation.RearmAfterFencing(attemptId);
        var affected = await bootstrapContext.ServerBootstrapOperations
            .Where(o => o.Id == request.OperationId && o.CompanyId == request.CompanyId && o.ServerId == request.ServerId &&
                o.AttemptId == attemptId && o.GuardedAttemptId == attemptId && o.Revision == previousRevision && o.State == previousState)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(o => o.State, ServerBootstrapState.Reserved)
                .SetProperty(o => o.UpdatedAt, operation.UpdatedAt)
                .SetProperty(o => o.Revision, operation.Revision), cancellationToken);
        if (affected == 1) return Result(ServerBootstrapState.Reserved, ToOutcome(observation));

        // Another caller changed the operation; the remote fence remains in place.
        var current = await bootstrapContext.ServerBootstrapOperations.AsNoTracking().SingleOrDefaultAsync(o =>
            o.Id == request.OperationId && o.CompanyId == request.CompanyId && o.ServerId == request.ServerId, cancellationToken)
            ?? throw new NotFoundException(LocalizedText.Select("Operação de cadastro não encontrada.", "Registration operation not found."),
                "server.bootstrap_operation_not_found");
        return Result(current.State, "state_changed");
    }

    private static RecoverServerBootstrapResult Result(ServerBootstrapState state, string outcome) =>
        new(ServerBootstrapGuard.ToClientState(state), outcome);

    private static string ToOutcome(BootstrapRecoveryObservation observation) => observation switch
    {
        BootstrapRecoveryObservation.NotRoot => "not_root",
        BootstrapRecoveryObservation.Busy => "busy",
        BootstrapRecoveryObservation.OwnershipConflict => "ownership_conflict",
        BootstrapRecoveryObservation.InterruptedUnknown => "interrupted_unknown",
        BootstrapRecoveryObservation.ResourcesRemain => "resources_remain",
        BootstrapRecoveryObservation.NeverStartedClean => "never_started_clean",
        BootstrapRecoveryObservation.StoppedClean => "stopped_clean",
        BootstrapRecoveryObservation.RebootedClean => "rebooted_clean",
        _ => "unavailable"
    };
}
