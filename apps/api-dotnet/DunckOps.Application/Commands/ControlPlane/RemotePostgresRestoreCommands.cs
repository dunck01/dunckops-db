using System;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace DunckOps.Application.Commands.ControlPlane;

public sealed record RemotePostgresRestoreDto(
    Guid Id,
    Guid SourceProvisionId,
    Guid BackupId,
    string TargetName,
    string State,
    DateTime CreatedAt,
    DateTime? DispatchedAtUtc,
    DateTime? CompletedAtUtc,
    DateTime? CheckedAtUtc,
    string? TargetContainerId,
    int? TargetPort,
    string? TargetVolumeName,
    string? VerifiedManifestSha256,
    long? RestoredBytes,
    int? RestoredFileCount,
    string? ComparisonProof);

public sealed record RemotePostgresRestoresDto(
    bool Enabled,
   
    IReadOnlyList<RemotePostgresRestoreDto> Items);

public sealed record RemotePostgresSeedResultDto(int RowCount, string ChecksumMd5);

public sealed record QueueRemotePostgresRestoreCommand(
    Guid CompanyId,
    Guid UserId,
    Guid ServerId,
    Guid ProvisionId,
    Guid BackupId,
    Guid RestoreId,
    string TargetName,
    bool IsolatedDestinationAcknowledged) : IRequest<RemotePostgresRestoreDto>, IQuotaMutationCommand, IAuditableCommand
{
    public string ActionName => "server.postgresql.restore.queue";
    public string EntityType => "RemotePostgresRestore";
    public Guid? EntityId => RestoreId;
    public object? AuditMetadata => new { ServerId, ProvisionId, BackupId, RestoreId, TargetName, IsolatedDestinationAcknowledged };
}

public sealed record ListRemotePostgresRestoresQuery(
    Guid CompanyId,
    Guid UserId,
    Guid ServerId,
    Guid ProvisionId) : IRequest<RemotePostgresRestoresDto>;

public sealed record ReconcileRemotePostgresRestoreCommand(
    Guid CompanyId,
    Guid UserId,
    Guid ServerId,
    Guid ProvisionId,
    Guid RestoreId) : IRequest<RemotePostgresRestoreDto>, IAuditableCommand
{
    public string ActionName => "server.postgresql.restore.reconcile";
    public string EntityType => "RemotePostgresRestore";
    public Guid? EntityId => RestoreId;
    public object? AuditMetadata => new { ServerId, ProvisionId, RestoreId };
}

public sealed record SeedRemotePostgresCommand(
    Guid CompanyId,
    Guid UserId,
    Guid ServerId,
    Guid ProvisionId) : IRequest<RemotePostgresSeedResultDto>, IAuditableCommand
{
    public string ActionName => "server.postgresql.seed";
    public string EntityType => "RemotePostgresProvision";
    public Guid? EntityId => ProvisionId;
    public object? AuditMetadata => new { ServerId, ProvisionId };
}

public interface IRemotePostgresRestoreReconciler
{
    Task<RemotePostgresRestoreDto> InspectAsync(Guid companyId, Guid restoreId, CancellationToken ct);
}

public sealed class RemotePostgresRestoreHandlers(
    IApplicationDbContext context,
    IServerAgentDbContext agents,
    IAuthorizationService authorization,
    IEncryptionService encryption,
    IConfiguration cfg,
    IRemotePostgresRestoreReconciler reconciler,
    IRemotePostgresSeeder seeder)
    : IRequestHandler<QueueRemotePostgresRestoreCommand, RemotePostgresRestoreDto>,
      IRequestHandler<ListRemotePostgresRestoresQuery, RemotePostgresRestoresDto>,
      IRequestHandler<ReconcileRemotePostgresRestoreCommand, RemotePostgresRestoreDto>,
      IRequestHandler<SeedRemotePostgresCommand, RemotePostgresSeedResultDto>
{
    public async Task<RemotePostgresRestoreDto> Handle(QueueRemotePostgresRestoreCommand r, CancellationToken ct)
    {
        await Authorize(r.CompanyId, r.UserId, r.ServerId, r.ProvisionId, ct);
        var previous = await agents.RemotePostgresRestores.AsNoTracking().SingleOrDefaultAsync(x => x.Id == r.RestoreId, ct);
        if (previous is not null)
        {
            if (previous.CompanyId != r.CompanyId || previous.SourceProvisionId != r.ProvisionId || previous.ServerId != r.ServerId ||
                previous.BackupId != r.BackupId || previous.TargetName != r.TargetName || previous.RequestedByUserId != r.UserId ||
                !r.IsolatedDestinationAcknowledged) throw Conflict();
            return Dto(previous);
        }
        if (!Enabled() || r.RestoreId == Guid.Empty || r.BackupId == Guid.Empty || !r.IsolatedDestinationAcknowledged) throw Conflict();
        if (string.IsNullOrWhiteSpace(r.TargetName) || !Regex.IsMatch(r.TargetName, @"\A[a-z][a-z0-9_]{0,62}\z"))
            throw new BusinessException(LocalizedText.Select(
                "O nome do banco alvo de restore deve iniciar com letra minúscula e conter apenas letras, números e sublinhados.",
                "The restore target database name must start with a lowercase letter and contain only letters, numbers, and underscores."),
                "remote_postgres.restore_invalid_target_name");


        _ = await context.Companies.SingleAsync(x => x.Id == r.CompanyId && x.IsActive, ct);

        var worker = await SeenAt(ct);
        if (worker is null || worker < DateTime.UtcNow.AddSeconds(-45))
            throw new BusinessException(LocalizedText.Select(
                "Executor de operações PostgreSQL indisponível. Nenhuma restauração foi enfileirada.",
                "Remote PostgreSQL worker unavailable. No restore was queued."), "remote_postgres.restore_worker_unavailable");

        var source = await agents.RemotePostgresProvisions.AsNoTracking().SingleAsync(x => x.Id == r.ProvisionId && x.CompanyId == r.CompanyId, ct);
        if (source.State != "ready" || source.CataloguedAtUtc is null || source.ContainerId is null || source.Port is null ||
            !await agents.ServerAgentBindings.AsNoTracking().AnyAsync(b => b.Id == source.BindingId && b.CompanyId == r.CompanyId &&
                b.ServerId == r.ServerId && b.AgentInstanceId == source.AgentInstanceId && b.Revision == source.BindingRevision && b.State == "active" && b.IsActive, ct))
            throw Conflict();

        if (r.TargetName == source.Name)
            throw new BusinessException(LocalizedText.Select(
                "O nome do destino deve ser diferente do cluster de origem para garantir isolamento estrito.",
                "The restore destination name must differ from the source cluster to enforce strict isolation."),
                "remote_postgres.restore_target_name_conflict");

        var backup = await agents.RemotePostgresBackups.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == r.BackupId && x.CompanyId == r.CompanyId && x.ProvisionId == r.ProvisionId && x.ServerId == r.ServerId, ct);
        if (backup is null || backup.State != "completed" || string.IsNullOrEmpty(backup.ManifestSha256) ||
            string.IsNullOrEmpty(backup.VolumeName) || backup.SizeBytes is null or <= 0)
            throw Conflict();

        if (backup.FixtureRowCount is null or <= 0 ||
            !Regex.IsMatch(backup.FixtureChecksumMd5 ?? "", @"\A[0-9a-f]{32}\z") ||
            backup.FixtureCapturedAtUtc is null || backup.DispatchedAtUtc is null ||
            backup.FixtureCapturedAtUtc > backup.DispatchedAtUtc)
            throw new BusinessException(LocalizedText.Select(
                "Este backup não possui referência histórica dos dados fictícios. Crie um novo backup após preparar os dados; a referência não pode ser reconstruída da origem atual.",
                "This backup has no historical fixture reference. Create a new backup after preparing fixture data; the reference cannot be reconstructed from the current source."),
                "remote_postgres.restore_fixture_reference_missing");

        if (await agents.RemotePostgresRestores.AsNoTracking().AnyAsync(x => x.CompanyId == r.CompanyId && x.SourceProvisionId == r.ProvisionId &&
            (x.State == "queued" || x.State == "dispatching" || x.State == "running" || x.State == "reconciliation_required"), ct))
            throw Conflict();

        var row = new RemotePostgresRestore
        {
            Id = r.RestoreId,
            CompanyId = r.CompanyId,
            ProjectId = source.ProjectId,
            ServerId = r.ServerId,
            SourceProvisionId = source.Id,
            BackupId = backup.Id,
            BindingId = source.BindingId,
            AgentInstanceId = source.AgentInstanceId,
            BindingRevision = source.BindingRevision,
            RequestedByUserId = r.UserId,
            TargetName = r.TargetName,
            Image = source.Image,
            Major = source.Major,
            EncryptedPassword = encryption.Encrypt(Convert.ToHexString(RandomNumberGenerator.GetBytes(32))),
            State = "queued",
            Revision = 1
        };

        agents.RemotePostgresRestores.Add(row);
        await agents.SaveChangesAsync(ct);
        return Dto(await agents.RemotePostgresRestores.AsNoTracking().SingleAsync(x => x.Id == row.Id && x.CompanyId == r.CompanyId, ct));
    }

    public async Task<RemotePostgresRestoresDto> Handle(ListRemotePostgresRestoresQuery r, CancellationToken ct)
    {
        await Authorize(r.CompanyId, r.UserId, r.ServerId, r.ProvisionId, ct);
        var rows = await agents.RemotePostgresRestores.AsNoTracking().Where(x => x.CompanyId == r.CompanyId &&
            x.SourceProvisionId == r.ProvisionId && x.ServerId == r.ServerId).OrderByDescending(x => x.CreatedAt).Take(50).ToListAsync(ct);
        return new(Enabled(), rows.Select(Dto).ToList());
    }

    public async Task<RemotePostgresRestoreDto> Handle(ReconcileRemotePostgresRestoreCommand r, CancellationToken ct)
    {
        await Authorize(r.CompanyId, r.UserId, r.ServerId, r.ProvisionId, ct);
        if (!await agents.RemotePostgresRestores.AsNoTracking().AnyAsync(x => x.Id == r.RestoreId && x.CompanyId == r.CompanyId &&
            x.SourceProvisionId == r.ProvisionId && x.ServerId == r.ServerId, ct)) throw Conflict();
        return await reconciler.InspectAsync(r.CompanyId, r.RestoreId, ct);
    }

    public async Task<RemotePostgresSeedResultDto> Handle(SeedRemotePostgresCommand r, CancellationToken ct)
    {
        await Authorize(r.CompanyId, r.UserId, r.ServerId, r.ProvisionId, ct);
        var source = await agents.RemotePostgresProvisions.AsNoTracking().SingleAsync(x => x.Id == r.ProvisionId && x.CompanyId == r.CompanyId, ct);
        if (source.State != "ready" || source.CataloguedAtUtc is null || source.ContainerId is null || source.Port is null ||
            !await agents.ServerAgentBindings.AsNoTracking().AnyAsync(b => b.Id == source.BindingId && b.CompanyId == r.CompanyId &&
                b.ServerId == r.ServerId && b.AgentInstanceId == source.AgentInstanceId && b.Revision == source.BindingRevision && b.State == "active" && b.IsActive, ct))
            throw Conflict();

        var target = new RemotePostgresTarget(new(source.CompanyId, source.ServerId, source.BindingId, source.AgentInstanceId, source.BindingRevision),
            source.Id, source.ProjectId, source.Name, source.Image, source.Major, encryption.Decrypt(source.EncryptedPassword));

        var res = await seeder.SeedAsync(target, ct);
        if (res is null) throw new BusinessException(LocalizedText.Select(
            "Falha ao semear dados fictícios determinísticos no cluster de origem.",
            "Failed to seed deterministic fixture data in source cluster."), "remote_postgres.seed_failed");

        return new(res.RowCount, res.ChecksumMd5);
    }

    private async Task Authorize(Guid company, Guid user, Guid server, Guid provision, CancellationToken ct)
    {
        if (!await authorization.HasRoleAtLeastAsync(company, user, "admin", ct) ||
            !await agents.RemotePostgresProvisions.AsNoTracking().AnyAsync(x => x.Id == provision && x.CompanyId == company &&
                x.ServerId == server && x.IsActive && context.Projects.Any(p => p.Id == x.ProjectId && p.CompanyId == company && p.IsActive) &&
                context.Servers.Any(s => s.Id == server && s.CompanyId == company && s.IsActive), ct)) throw new ForbiddenException();
    }

    private bool Enabled() => bool.TryParse(cfg["REMOTE_POSTGRES_BACKUPS_ENABLED"], out var value) && value;

    private Task<DateTime?> SeenAt(CancellationToken ct) => agents.RemotePostgresBackupWorkerHeartbeats.AsNoTracking()
        .Where(x => x.Id == 1).Select(x => (DateTime?)x.SeenAtUtc).SingleOrDefaultAsync(ct);

    public static RemotePostgresRestoreDto Dto(RemotePostgresRestore x) => new(
        x.Id, x.SourceProvisionId, x.BackupId, x.TargetName, x.State, x.CreatedAt,
        x.DispatchedAtUtc, x.CompletedAtUtc, x.CheckedAtUtc, x.TargetContainerId,
        x.TargetPort, x.TargetVolumeName, x.VerifiedManifestSha256, x.RestoredBytes, x.RestoredFileCount, x.ComparisonProof);

    private static BusinessException Conflict() => new(LocalizedText.Select(
        "Restauração física remota indisponível ou divergente. Confira consentimento, backup concluído e operações existentes; não repita um resultado incerto.",
        "Remote physical restore unavailable or divergent. Check consent, completed backup and existing operations; do not retry an uncertain result."),
        "remote_postgres.restore_conflict");
}
