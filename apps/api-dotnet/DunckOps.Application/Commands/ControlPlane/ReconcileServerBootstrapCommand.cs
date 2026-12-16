using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

public sealed record ReconcileServerBootstrapCommand(Guid CompanyId, Guid UserId, Guid ServerId, Guid OperationId)
    : IRequest<ReconcileServerBootstrapResult>, IAuditableCommand
{
    public string ActionName => "server.bootstrap.reconcile";
    public string EntityType => "ServerBootstrapOperation";
    public Guid? EntityId => OperationId;
    public object? AuditMetadata => new { ServerId, OperationId };
    public object? AuditResultMetadata(object? response) => response is ReconcileServerBootstrapResult result
        ? new { result.State, result.Confirmed } : null;
}

public sealed record ReconcileServerBootstrapResult(string State, bool Confirmed);

public sealed class ReconcileServerBootstrapCommandHandler(
    IApplicationDbContext context,
    IServerBootstrapDbContext bootstrapContext,
    IAuthorizationService authorization,
    IEncryptionService encryption,
    IControlPlaneOrchestrator orchestrator) : IRequestHandler<ReconcileServerBootstrapCommand, ReconcileServerBootstrapResult>
{
    public async Task<ReconcileServerBootstrapResult> Handle(ReconcileServerBootstrapCommand request, CancellationToken cancellationToken)
    {
        if (!await authorization.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
            throw new ForbiddenException();

        var operation = await bootstrapContext.ServerBootstrapOperations.AsNoTracking().SingleOrDefaultAsync(o =>
            o.Id == request.OperationId && o.CompanyId == request.CompanyId && o.ServerId == request.ServerId, cancellationToken)
            ?? throw new NotFoundException(LocalizedText.Select("Operação de cadastro não encontrada.", "Registration operation not found."), "server.bootstrap_operation_not_found");
        if (operation.State == ServerBootstrapState.Completed)
            return Result(operation.State);
        if (!operation.AttemptId.HasValue || operation.State is not (ServerBootstrapState.Executing or ServerBootstrapState.Verifying or
                ServerBootstrapState.OutcomeUnknown or ServerBootstrapState.ReconciliationRequired))
            return Result(operation.State);

        var access = await ServerBootstrapAccessResolver.ResolveAsync(context, encryption, operation, cancellationToken);
        var attemptId = operation.AttemptId.Value;
        var confirmed = await orchestrator.VerifyServiceUserBootstrapAsync(operation.Host, operation.SshPort,
            access.Server.SshUser, access.PrivateKey, operation.ExpectedFingerprint, operation.Id, attemptId, cancellationToken);
        if (!confirmed) return Result(operation.State);

        var previousRevision = operation.Revision;
        var previousState = operation.State;
        operation.CompleteAfterReconciliation(attemptId);
        var affected = await bootstrapContext.ServerBootstrapOperations
            .Where(o => o.Id == request.OperationId && o.CompanyId == request.CompanyId && o.ServerId == request.ServerId &&
                o.AttemptId == attemptId && o.Revision == previousRevision && o.State == previousState)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(o => o.State, ServerBootstrapState.Completed)
                .SetProperty(o => o.CompletedAtUtc, operation.CompletedAtUtc)
                .SetProperty(o => o.UpdatedAt, operation.UpdatedAt)
                .SetProperty(o => o.Revision, operation.Revision), cancellationToken);
        if (affected == 1) return Result(ServerBootstrapState.Completed);

        // Another request changed the state; do not overwrite or infer its result.
        var current = await bootstrapContext.ServerBootstrapOperations.AsNoTracking().SingleOrDefaultAsync(o =>
            o.Id == request.OperationId && o.CompanyId == request.CompanyId && o.ServerId == request.ServerId, cancellationToken)
            ?? throw new NotFoundException(LocalizedText.Select("Operação de cadastro não encontrada.", "Registration operation not found."), "server.bootstrap_operation_not_found");
        return Result(current.State);
    }

    private static ReconcileServerBootstrapResult Result(ServerBootstrapState state) =>
        new(ServerBootstrapGuard.ToClientState(state), state == ServerBootstrapState.Completed);
}
