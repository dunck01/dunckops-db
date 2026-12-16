using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.EngineSources;

public sealed record ReconcileMySqlTargetCommand(Guid CompanyId, Guid UserId, Guid TargetSourceId, string Engine)
    : IRequest<Unit>, IAuditableCommand
{
    public string ActionName => $"{Engine}.target_reconcile_absent";
    public string EntityType => "EngineSource";
    public Guid? EntityId => TargetSourceId;
    public object AuditMetadata => new { TargetSourceId, Engine };
}

public sealed class ReconcileMySqlTargetCommandHandler(IEngineDbContext context, IAuthorizationService authorization,
    IEngineJobPersistence persistence) : IRequestHandler<ReconcileMySqlTargetCommand, Unit>
{
    public async Task<Unit> Handle(ReconcileMySqlTargetCommand request, CancellationToken ct)
    {
        if (request.Engine is not ("mysql" or "mariadb") ||
            !await authorization.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", ct) ||
            !await context.Users.AsNoTracking().AnyAsync(u => u.Id == request.UserId && u.IsActive && u.Status == UserStatus.Active, ct) ||
            !await context.Companies.AsNoTracking().AnyAsync(c => c.Id == request.CompanyId && c.IsActive, ct))
            throw new ForbiddenException();
        await persistence.ReconcileAbsentMySqlTargetAsync(request.CompanyId, request.TargetSourceId, request.Engine, ct);
        return Unit.Value;
    }
}
