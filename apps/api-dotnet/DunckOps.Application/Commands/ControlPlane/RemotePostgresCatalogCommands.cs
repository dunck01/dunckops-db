using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

public sealed record RegisterRemotePostgresCatalogCommand(Guid CompanyId, Guid UserId, Guid ServerId, Guid OperationId)
    : IRequest<RemotePostgresProvisionDto>, IQuotaMutationCommand, IAuditableCommand
{
    public string ActionName => "server.postgresql.catalog.register";
    public string EntityType => "RemotePostgresProvision";
    public Guid? EntityId => OperationId;
    public object? AuditMetadata => new { ServerId, OperationId };
    public object? AuditResultMetadata(object? response) => response is RemotePostgresProvisionDto x
        ? new { x.Id, x.ProjectId, x.CataloguedAtUtc } : null;
}

public sealed record RemotePostgresCatalogDto(Guid Id, Guid ProjectId, Guid ServerId, Guid BindingId,
    Guid AgentInstanceId, long BindingRevision, string Name, string Major, string State, string ContainerId,
    int Port, DateTime CataloguedAtUtc);
public sealed record ListRemotePostgresCatalogQuery(Guid CompanyId, Guid UserId, Guid? ProjectId)
    : IRequest<IReadOnlyList<RemotePostgresCatalogDto>>;

public sealed class RemotePostgresCatalogHandlers(IApplicationDbContext context, IServerAgentDbContext agents,
    IAuthorizationService authorization)
    : IRequestHandler<RegisterRemotePostgresCatalogCommand, RemotePostgresProvisionDto>,
      IRequestHandler<ListRemotePostgresCatalogQuery, IReadOnlyList<RemotePostgresCatalogDto>>
{
    public async Task<RemotePostgresProvisionDto> Handle(RegisterRemotePostgresCatalogCommand r, CancellationToken ct)
    {
        if (!await authorization.HasRoleAtLeastAsync(r.CompanyId, r.UserId, "admin", ct)) throw new ForbiddenException();
        var op = await agents.RemotePostgresProvisions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == r.OperationId &&
            x.CompanyId == r.CompanyId && x.ServerId == r.ServerId && x.IsActive, ct) ?? throw Conflict();
        if (!await context.Projects.AsNoTracking().AnyAsync(x => x.Id == op.ProjectId && x.CompanyId == r.CompanyId && x.IsActive, ct) ||
            !await context.Servers.AsNoTracking().AnyAsync(x => x.Id == r.ServerId && x.CompanyId == r.CompanyId && x.IsActive, ct))
            throw Conflict();
        // Persistent identity, never inferred from ServerId or a container name. No remote I/O in this transaction.
        if (!await agents.ServerAgentBindings.AsNoTracking().AnyAsync(x => x.Id == op.BindingId && x.CompanyId == r.CompanyId &&
            x.ServerId == r.ServerId && x.AgentInstanceId == op.AgentInstanceId && x.Revision == op.BindingRevision &&
            x.State == "active" && x.IsActive, ct)) throw Conflict();
        if (op.CataloguedAtUtc is not null) return Dto(op); // Same reserved slot, no additional quota consumption.
        if (op.State != "ready" || op.ContainerId is null || op.Port is null) throw Conflict();
        var now = DateTime.UtcNow;
        var changed = await agents.RemotePostgresProvisions.Where(x => x.Id == op.Id && x.CompanyId == r.CompanyId &&
            x.Revision == op.Revision && x.State == "ready" && x.CataloguedAtUtc == null && x.IsActive &&
            agents.ServerAgentBindings.Any(b => b.Id == x.BindingId && b.CompanyId == x.CompanyId && b.ServerId == x.ServerId &&
                b.AgentInstanceId == x.AgentInstanceId && b.Revision == x.BindingRevision && b.State == "active" && b.IsActive) &&
            context.Projects.Any(p => p.Id == x.ProjectId && p.CompanyId == x.CompanyId && p.IsActive) &&
            context.Servers.Any(s => s.Id == x.ServerId && s.CompanyId == x.CompanyId && s.IsActive))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.CataloguedAtUtc, now).SetProperty(x => x.CataloguedByUserId, r.UserId)
                .SetProperty(x => x.Revision, x => x.Revision + 1).SetProperty(x => x.UpdatedAt, now), ct);
        if (changed != 1) throw Conflict();
        // Return persisted microsecond precision, identical to subsequent idempotent reads.
        return Dto(await agents.RemotePostgresProvisions.AsNoTracking().SingleAsync(x => x.Id == op.Id && x.CompanyId == r.CompanyId, ct));
    }

    public async Task<IReadOnlyList<RemotePostgresCatalogDto>> Handle(ListRemotePostgresCatalogQuery r, CancellationToken ct)
    {
        // Dedicated resources do not inherit legacy database ACLs. Admin-only until explicit grants are supported.
        if (!await authorization.HasRoleAtLeastAsync(r.CompanyId, r.UserId, "admin", ct)) return [];
        return await agents.RemotePostgresProvisions.AsNoTracking().Where(x => x.CompanyId == r.CompanyId && x.IsActive &&
            x.CataloguedAtUtc != null && (r.ProjectId == null || x.ProjectId == r.ProjectId) &&
            context.Projects.Any(p => p.Id == x.ProjectId && p.CompanyId == r.CompanyId && p.IsActive))
            .OrderByDescending(x => x.CataloguedAtUtc).Select(x => new RemotePostgresCatalogDto(x.Id, x.ProjectId,
                x.ServerId, x.BindingId, x.AgentInstanceId, x.BindingRevision, x.Name, x.Major, x.State,
                x.ContainerId!, x.Port!.Value, x.CataloguedAtUtc!.Value)).ToListAsync(ct);
    }

    private static RemotePostgresProvisionDto Dto(DunckOps.Domain.Entities.RemotePostgresProvision x) =>
        new(x.Id, x.ProjectId, x.Name, x.State, x.Major, x.ContainerId, x.Port, x.CataloguedAtUtc);
    private static BusinessException Conflict() => new(LocalizedText.Select(
        "Não foi possível vincular o PostgreSQL remoto ao catálogo. Confira o projeto, a identidade do agente e reconcilie o recurso existente.",
        "Unable to link remote PostgreSQL to the catalog. Check the project and agent identity, and reconcile the existing resource."),
        "remote_postgres.catalog_conflict");
}
