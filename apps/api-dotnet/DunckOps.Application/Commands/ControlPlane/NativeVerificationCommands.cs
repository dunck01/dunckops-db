using DunckOps.Application.Common;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace DunckOps.Application.Commands.ControlPlane;

// Recurring restore proof for native engines (MySQL, MariaDB, MongoDB, Cassandra): frequency per database, run on demand, history.
public sealed record RequestNativeVerificationCommand(Guid CompanyId, Guid UserId, Guid DatabaseId) : IRequest<Guid>, IAuditableCommand
{
    public string ActionName => "native_verification.request";
    public string EntityType => "DatabaseInstance";
    public Guid? EntityId => DatabaseId;
    public object AuditMetadata => new { };
}

// GfsDaily null turns GFS off (snapshots follow the plan's retention in days).
public sealed record SetNativeVerificationScheduleCommand(Guid CompanyId, Guid UserId, Guid DatabaseId, string Schedule,
    int? GfsDaily = null, int? GfsWeekly = null, int? GfsMonthly = null, int? GfsHourly = null, int? GfsYearly = null, string? Cron = null, int? MaxBackupMiB = null) : IRequest<Unit>, IAuditableCommand
{
    public string ActionName => "native_verification.schedule";
    public string EntityType => "DatabaseInstance";
    public Guid? EntityId => DatabaseId;
    public object AuditMetadata => new { Schedule, GfsDaily, GfsWeekly, GfsMonthly, GfsHourly, GfsYearly };
}

public sealed record GetNativeVerificationQuery(Guid CompanyId, Guid UserId, Guid DatabaseId) : IRequest<NativeVerificationView>;

internal static class NativeVerificationTarget
{
    public static async Task<(DatabaseInstance Database, EngineSource Source, string Engine)> ResolveAsync(
        IEngineDbContext context, IConfiguration configuration, Guid companyId, Guid databaseId, CancellationToken ct)
    {
        var database = await context.DatabaseInstances.SingleOrDefaultAsync(d => d.Id == databaseId && d.CompanyId == companyId && d.IsActive &&
            (d.Engine == DatabaseEngine.Cassandra || d.Engine == DatabaseEngine.Mysql || d.Engine == DatabaseEngine.Mariadb ||
             d.Engine == DatabaseEngine.Mongodb), ct)
            ?? throw new NotFoundException(LocalizedText.Select("Banco ou origem não encontrado.", "Database or source not found."));
        var engine = database.Engine switch { DatabaseEngine.Mysql => "mysql", DatabaseEngine.Mariadb => "mariadb", DatabaseEngine.Mongodb => "mongodb", _ => "cassandra" };
        var source = await context.EngineSources.AsNoTracking().SingleOrDefaultAsync(s => s.CompanyId == companyId &&
            s.DatabaseInstanceId == database.Id && s.Engine == engine && s.IsActive && s.State == "active", ct)
            ?? throw new NotFoundException(LocalizedText.Select("Banco ou origem não encontrado.", "Database or source not found."));
        return (database, source, engine);
    }

    public static async Task RequireAdminAsync(IEngineDbContext context, IAuthorizationService authorization, Guid companyId, Guid userId, CancellationToken ct)
    {
        if (!await authorization.HasRoleAtLeastAsync(companyId, userId, "admin", ct) ||
            !await context.Users.AsNoTracking().AnyAsync(u => u.Id == userId && u.IsActive && u.Status == UserStatus.Active, ct))
            throw new ForbiddenException();
    }
}

public sealed class RequestNativeVerificationHandler(IEngineDbContext context, IAuthorizationService authorization,
    IEngineInitialProtectionJobs protection, IConfiguration configuration) : IRequestHandler<RequestNativeVerificationCommand, Guid>
{
    public async Task<Guid> Handle(RequestNativeVerificationCommand request, CancellationToken ct)
    {
        await NativeVerificationTarget.RequireAdminAsync(context, authorization, request.CompanyId, request.UserId, ct);
        var (database, source, engine) = await NativeVerificationTarget.ResolveAsync(context, configuration, request.CompanyId, request.DatabaseId, ct);
        return await protection.RequestVerificationAsync(request.CompanyId, request.UserId, source.ProjectId, database.Id, source.Id, engine, ct);
    }
}

public sealed class SetNativeVerificationScheduleHandler(IEngineDbContext context, IAuthorizationService authorization,
    IConfiguration configuration) : IRequestHandler<SetNativeVerificationScheduleCommand, Unit>
{
    public async Task<Unit> Handle(SetNativeVerificationScheduleCommand request, CancellationToken ct)
    {
        await NativeVerificationTarget.RequireAdminAsync(context, authorization, request.CompanyId, request.UserId, ct);
        if (request.Schedule is not ("daily" or "weekly" or "manual" or "cron"))
            throw new ArgumentException(LocalizedText.Select("Frequência inválida.", "Invalid frequency."));
        if (request.GfsHourly is < 0 or > 168 || request.GfsYearly is < 0 or > 10)
            throw new ArgumentException(LocalizedText.Select("GFS: use 0–168 horas e 0–10 anos.", "GFS: use 0–168 hours and 0–10 years."));
        if (request.GfsDaily is < 1 or > 90 || request.GfsWeekly is < 0 or > 52 || request.GfsMonthly is < 0 or > 36)
            throw new ArgumentException(LocalizedText.Select("GFS: use 1–90 dias, 0–52 semanas e 0–36 meses.", "GFS: use 1–90 days, 0–52 weeks and 0–36 months."));
        var (database, _, _) = await NativeVerificationTarget.ResolveAsync(context, configuration, request.CompanyId, request.DatabaseId, ct);
        var cron = string.IsNullOrWhiteSpace(request.Cron) ? null : request.Cron.Trim();
        if (request.Schedule == "cron" && (cron is null || cron.Length > 120 ||
            cron.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length != 5 ||
            !Cronos.CronExpression.TryParse(cron, out var expression) || expression.GetNextOccurrence(DateTime.UtcNow) is null))
            throw new ArgumentException(LocalizedText.Select("Cron inválido. Use cinco campos em UTC, por exemplo 0 3 * * *.", "Invalid cron. Use five UTC fields, for example 0 3 * * *."));
        database.SetNativeVerificationSchedule(request.Schedule, cron);
        if (request.MaxBackupMiB is <= 0)
            throw new ArgumentException(LocalizedText.Select("O limite por backup deve ser positivo.", "The per-backup limit must be positive."));
        database.SetNativeMaxBackupMiB(request.MaxBackupMiB);
        database.SetNativeGfs(request.GfsDaily, request.GfsWeekly, request.GfsMonthly, request.GfsHourly, request.GfsYearly);
        await context.SaveChangesAsync(ct);
        return Unit.Value;
    }
}

public sealed class GetNativeVerificationHandler(IEngineDbContext context, IAuthorizationService authorization,
    IEngineInitialProtectionJobs protection, IConfiguration configuration) : IRequestHandler<GetNativeVerificationQuery, NativeVerificationView>
{
    public async Task<NativeVerificationView> Handle(GetNativeVerificationQuery request, CancellationToken ct)
    {
        _ = await authorization.AssertDatabasePermissionAsync(request.CompanyId, request.UserId, request.DatabaseId, "view_backups", ct)
            ?? throw new NotFoundException(LocalizedText.Select("Banco ou origem não encontrado.", "Database or source not found."));
        var (database, source, _) = await NativeVerificationTarget.ResolveAsync(context, configuration, request.CompanyId, request.DatabaseId, ct);
        return await protection.DescribeVerificationsAsync(request.CompanyId, database.Id, source.Id, database.NativeVerificationSchedule, ct, database.NativeVerificationCron, database.NativeScheduleChangedAtUtc)
            with { GfsDaily = database.NativeGfsDaily, GfsWeekly = database.NativeGfsWeekly, GfsMonthly = database.NativeGfsMonthly, GfsHourly = database.NativeGfsHourly, GfsYearly = database.NativeGfsYearly, MaxBackupMiB = database.NativeMaxBackupMiB };
    }
}
