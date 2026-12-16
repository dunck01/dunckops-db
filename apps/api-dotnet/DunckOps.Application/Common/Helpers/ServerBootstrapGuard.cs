using DunckOps.Application.Interfaces;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Common.Helpers;

public static class ServerBootstrapGuard
{
    public static async Task EnsureResolvedAsync(IServerBootstrapDbContext context, Guid companyId, Guid serverId, CancellationToken cancellationToken)
    {
        if (await context.ServerBootstrapOperations.AsNoTracking().AnyAsync(o => o.CompanyId == companyId &&
                o.ServerId == serverId && o.State != ServerBootstrapState.Completed, cancellationToken))
            ThrowUnresolved();
    }

    // Reserved has never claimed an attempt and can be cancelled with optimistic concurrency.
    public static void EnsureDeletable(IReadOnlyCollection<ServerBootstrapOperation> operations)
    {
        if (operations.Any(o => o.State is not (ServerBootstrapState.Reserved or ServerBootstrapState.Completed)))
            ThrowUnresolved();
    }

    private static void ThrowUnresolved() => throw new BusinessException(LocalizedText.Select(
        "O cadastro deste servidor tem resultado pendente ou desconhecido e precisa de reconciliação antes desta ação.",
        "This server registration has a pending or unknown result and requires reconciliation before this action."),
        "server.bootstrap_unresolved");

    public static string ToClientState(ServerBootstrapState state) => state switch
    {
        ServerBootstrapState.Reserved => "reserved",
        ServerBootstrapState.Executing => "executing",
        ServerBootstrapState.Verifying => "verifying",
        ServerBootstrapState.OutcomeUnknown => "outcome_unknown",
        ServerBootstrapState.ReconciliationRequired => "reconciliation_required",
        ServerBootstrapState.Completed => "completed",
        _ => "reconciliation_required"
    };
}
