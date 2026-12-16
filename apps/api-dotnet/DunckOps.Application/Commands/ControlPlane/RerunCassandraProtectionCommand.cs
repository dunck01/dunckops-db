using DunckOps.Application.Common;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace DunckOps.Application.Commands.ControlPlane;

public sealed record RerunCassandraProtectionCommand(Guid CompanyId, Guid UserId, Guid DatabaseId, bool Consent)
    : IRequest<EngineInitialProtectionSchedule>, IAuditableCommand
{
    public string ActionName => "cassandra.protection.rerun";
    public string EntityType => "DatabaseInstance";
    public Guid? EntityId => DatabaseId;
    public object AuditMetadata => new { Consent };
}

public sealed class RerunCassandraProtectionHandler(IEngineDbContext context, IAuthorizationService authorization,
    IEngineInitialProtectionJobs protection, IConfiguration configuration) : IRequestHandler<RerunCassandraProtectionCommand, EngineInitialProtectionSchedule>
{
    public async Task<EngineInitialProtectionSchedule> Handle(RerunCassandraProtectionCommand request, CancellationToken ct)
    {
        if (!await authorization.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", ct) ||
            !await context.Users.AsNoTracking().AnyAsync(u => u.Id == request.UserId && u.IsActive && u.Status == UserStatus.Active, ct))
            throw new ForbiddenException();
        if (!request.Consent)
            throw new ForbiddenException(LocalizedText.Select("Autorize o I/O e a renovação da cadeia antes de reiniciar a proteção.",
                "Authorize I/O and chain renewal before re-running protection."), "engine_protection.consent_required");
        var database = await context.DatabaseInstances.AsNoTracking().SingleOrDefaultAsync(d => d.Id == request.DatabaseId &&
            d.CompanyId == request.CompanyId && d.IsActive && (d.Engine == DatabaseEngine.Cassandra || d.Engine == DatabaseEngine.Mysql ||
            d.Engine == DatabaseEngine.Mariadb || d.Engine == DatabaseEngine.Mongodb), ct) ?? throw new NotFoundException(LocalizedText.Select("Banco ou origem não encontrado.", "Database or source not found."));
        var engine = database.Engine switch { DatabaseEngine.Mysql => "mysql", DatabaseEngine.Mariadb => "mariadb", DatabaseEngine.Mongodb => "mongodb", _ => "cassandra" };
        var source = await context.EngineSources.AsNoTracking().SingleOrDefaultAsync(s => s.CompanyId == request.CompanyId &&
            s.DatabaseInstanceId == database.Id && s.Engine == engine && s.IsActive && s.State == "active", ct) ?? throw new NotFoundException(LocalizedText.Select("Banco ou origem não encontrado.", "Database or source not found."));
        return await protection.RestartAsync(new(request.CompanyId, request.UserId, source.ProjectId,
            database.Id, source.Id, engine, database.Version, true), ct);
    }
}
