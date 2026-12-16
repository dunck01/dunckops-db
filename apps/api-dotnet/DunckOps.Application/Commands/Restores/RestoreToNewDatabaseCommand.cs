using System.Globalization;
using System.Text.RegularExpressions;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.Restores;

// Restores an engine-managed database into a NEW managed database: the latest verified snapshot, or a UTC instant
// inside the sealed window of the current chain or of an earlier terminated binlog chain. The source database is never modified.
public sealed record RestoreToNewDatabaseCommand(Guid CompanyId, Guid UserId, Guid DatabaseId, string Name,
    string Username, string Password, string? TargetTimeUtc, bool ProtectionConsent) : IRequest<EngineDatabaseRestoreSchedule>;

public sealed class RestoreToNewDatabaseCommandHandler(IApplicationDbContext context, IAuthorizationService authorization, IEnginePitrReader pitr, IEngineDatabaseRestoreJobs jobs)
    : IRequestHandler<RestoreToNewDatabaseCommand, EngineDatabaseRestoreSchedule>
{
    private static readonly Regex UtcSeconds = new("^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z$", RegexOptions.CultureInvariant);

    public async Task<EngineDatabaseRestoreSchedule> Handle(RestoreToNewDatabaseCommand request, CancellationToken ct)
    {
        var database = await authorization.AssertDatabasePermissionAsync(request.CompanyId, request.UserId, request.DatabaseId, "restore", ct)
            ?? throw new NotFoundException(LocalizedText.Select("Banco não encontrado.", "Database not found."));
        var engine = database.Engine switch
        {
            DatabaseEngine.Cassandra => "cassandra", DatabaseEngine.Mysql => "mysql", DatabaseEngine.Mariadb => "mariadb",
            DatabaseEngine.Mongodb => "mongodb", _ => null
        };
        if (engine is null)
            throw new BusinessException(LocalizedText.Select(
                "A restauração para um banco novo ainda não está disponível para este engine.",
                "Restore into a new database is not available for this engine yet."), "restore.engine_not_supported");
        if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrEmpty(request.Password))
            throw new ArgumentException(LocalizedText.Select("Informe nome, usuário e senha do banco restaurado.",
                "Provide the restored database name, user and password."));

        var evidence = await pitr.ReadAsync(request.CompanyId, database.Id, ct);
        Guid snapshotId;
        Guid? collectionId = null;
        string? target = null;
        if (string.IsNullOrWhiteSpace(request.TargetTimeUtc))
        {
            snapshotId = evidence.SnapshotId ?? throw new BusinessException(LocalizedText.Select(
                "Ainda não há snapshot verificado para restaurar.", "There is no verified snapshot to restore yet."), "restore.snapshot_unavailable");
        }
        else
        {
            if (!UtcSeconds.IsMatch(request.TargetTimeUtc) || !DateTime.TryParse(request.TargetTimeUtc, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var instant))
                throw new BusinessException(LocalizedText.Select("Informe o instante em UTC com segundos inteiros (AAAA-MM-DDTHH:mm:ssZ).",
                    "Provide the instant in UTC with whole seconds (YYYY-MM-DDTHH:mm:ssZ)."), "utc_whole_seconds_required");
            EnginePitrWindow? window = evidence.CollectionId is { } chain && evidence.CollectionSnapshotId is { } baseSnapshot &&
                evidence.CoverageEndUtc is { } coverage && evidence.CollectionSnapshotCompletedAtUtc is { } baseCompleted
                    ? new(chain, baseSnapshot, baseCompleted, coverage) : null;
            if (window is null || instant <= window.StartUtc || instant > window.EndUtc)
                window = engine is "mysql" or "mariadb"
                    ? (await pitr.ReadClosedWindowsAsync(request.CompanyId, database.Id,
                        evidence.ChainState == "collecting" ? evidence.CollectionId : null, ct))
                        .FirstOrDefault(w => instant > w.StartUtc && instant <= w.EndUtc)
                    : null;
            if (window is null)
                throw new BusinessException(LocalizedText.Select(
                    "O instante pedido está fora da janela selada de PITR.", "The requested instant is outside the sealed PITR window."),
                    "target_outside_coverage");
            snapshotId = window.SnapshotId;
            collectionId = window.CollectionId;
            target = request.TargetTimeUtc;
        }

        return await jobs.ScheduleAsync(new EngineDatabaseRestoreRequest(request.CompanyId, request.UserId, database.ProjectId,
            database.Id, engine, request.Name.Trim(), request.Username.Trim(), request.Password, snapshotId, collectionId, target,
            request.ProtectionConsent), ct);
    }
}
