using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

public record DeleteServerCommand(Guid CompanyId, Guid UserId, Guid ServerId) : IRequest<bool>;

public class DeleteServerCommandHandler : IRequestHandler<DeleteServerCommand, bool>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IServerBootstrapDbContext _bootstrapContext;
    private readonly IServerAgentDbContext _agentContext;

    public DeleteServerCommandHandler(IApplicationDbContext context, IAuthorizationService authorizationService, IServerBootstrapDbContext bootstrapContext,
        IServerAgentDbContext agentContext)
    {
        _context = context;
        _authorizationService = authorizationService;
        _bootstrapContext = bootstrapContext;
        _agentContext = agentContext;
    }

    public async Task<bool> Handle(DeleteServerCommand request, CancellationToken cancellationToken)
    {
        if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
        {
            throw new ForbiddenException();
        }

        var server = await _context.Servers
            .FirstOrDefaultAsync(s => s.Id == request.ServerId && s.CompanyId == request.CompanyId, cancellationToken);

        if (server == null) return false;

        // Agent bindings, workflows and observations are preserved evidence (FK RESTRICT): such servers are
        // archived (hidden, host freed) once the agent is revoked, never deleted.
        var hasAgentHistory = await _agentContext.ServerAgentBindings.AnyAsync(b => b.CompanyId == request.CompanyId && b.ServerId == server.Id, cancellationToken) ||
            await _agentContext.ServerAgentWorkflows.AnyAsync(w => w.CompanyId == request.CompanyId && w.ServerId == server.Id, cancellationToken) ||
            await _agentContext.ServerConnectionObservations.AnyAsync(o => o.CompanyId == request.CompanyId && o.ServerId == server.Id, cancellationToken);
        if (await _context.DatabaseInstances.AnyAsync(d => d.ServerId == server.Id, cancellationToken))
            throw new ConflictException(LocalizedText.Select(
                "Existem bancos associados a este servidor. Remova-os antes de excluir o cadastro.",
                "There are databases linked to this server. Remove them before deleting the registration."),
                "server.databases_present");
        if (hasAgentHistory)
        {
            var bindingInUse = await _agentContext.ServerAgentBindings.AnyAsync(b => b.CompanyId == request.CompanyId && b.ServerId == server.Id && b.State != "revoked", cancellationToken);
            var workflowInFlight = await _agentContext.ServerAgentWorkflows.AnyAsync(w => w.CompanyId == request.CompanyId && w.ServerId == server.Id &&
                (w.State == "planned" || w.State == "running" || w.State == "uncertain"), cancellationToken);
            if (bindingInUse || workflowInFlight)
                throw new ConflictException(LocalizedText.Select(
                    "O agente DunckOps ainda está vinculado ou há uma operação em andamento. Desinstale ou revogue o agente pelo assistente antes de remover o servidor.",
                    "The DunckOps agent is still bound or an operation is in progress. Uninstall or revoke the agent through the wizard before removing the server."),
                    "server.agent_history_present");
            // Agent history is preserved evidence: archive the registration instead of deleting it.
            server.ArchivedAt = DateTime.UtcNow;
            server.Deactivate();
            _context.AuditLogs.Add(new AuditLog
            {
                CompanyId = request.CompanyId,
                UserId = request.UserId,
                EntityId = server.Id,
                EntityType = "Server",
                Action = "server.archived",
                Metadata = System.Text.Json.JsonSerializer.Serialize(new { server.Host, server.SshPort, server.Name })
            });
            await _context.SaveChangesAsync(cancellationToken);
            return true;
        }

        var bootstraps = await _bootstrapContext.ServerBootstrapOperations
            .Where(o => o.CompanyId == request.CompanyId && o.ServerId == server.Id)
            .ToListAsync(cancellationToken);
        ServerBootstrapGuard.EnsureDeletable(bootstraps);
        if (bootstraps.Count > 0)
        {
            // Keep a signed audit summary before removing completed bootstrap records with the server.
            _context.AuditLogs.Add(new AuditLog
            {
                CompanyId = request.CompanyId,
                UserId = request.UserId,
                EntityId = server.Id,
                EntityType = "Server",
                Action = "server.bootstrap_history_removed",
                Metadata = System.Text.Json.JsonSerializer.Serialize(new
                {
                    operations = bootstraps.Select(o => new { o.Id, o.RequestedByUserId, state = o.State.ToString(), o.CompletedAtUtc })
                })
            });
            _bootstrapContext.ServerBootstrapOperations.RemoveRange(bootstraps);
        }
        _context.Servers.Remove(server);
        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException(LocalizedText.Select(
                "O estado do cadastro mudou durante a operação. Atualize a lista e verifique o resultado.",
                "The registration state changed during the operation. Refresh the list and check the result."),
                "server.bootstrap_state_changed");
        }

        return true;
    }
}
