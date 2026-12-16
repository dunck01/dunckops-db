using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Services;

public static class DedicatedAgentOperationGuard
{
    public static async Task RejectGlobalMutationAsync(IQueryable<ServerAgentBinding> bindings, Guid companyId, Guid? serverId, CancellationToken cancellationToken)
    {
        if (serverId is not { } id || id == Guid.Empty) return;
        // Revocation must not silently re-enable the global runner for this server.
        if (await bindings.AsNoTracking().AnyAsync(b => b.CompanyId == companyId && b.ServerId == id && b.IsActive, cancellationToken))
            throw new ForbiddenException(LocalizedText.Select(
                "Este servidor tem agente dedicado. A operação global não pode alterá-lo.",
                "This server has a dedicated agent. The global operation cannot change it."),
                "server_agent.global_operation_blocked");
    }
}
