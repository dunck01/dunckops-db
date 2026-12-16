using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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

// Only ciphertext is snapshotted. Never serialize this record into an HTTP response/audit event.
// Provider null: snapshots taken before Azure/SFTP support, always S3-compatible.
public sealed record RemotePostgresStorageSnapshot(Guid StorageId, string Endpoint, string Bucket, string Region,
    string AccessKeyCiphertext, string SecretKeyCiphertext, StorageProvider? Provider = null, string? HostKeyFingerprint = null)
{
    public override string ToString() => nameof(RemotePostgresStorageSnapshot);
    public bool Matches(StorageConfig storage) => storage.Id == StorageId && storage.IsActive && storage.Provider != StorageProvider.Local &&
        (Provider is null ? storage.Provider is not (StorageProvider.Azure or StorageProvider.Sftp) : storage.Provider == Provider) &&
        storage.AccessKeySecret?.IsActive == true && storage.SecretKeySecret?.IsActive == true &&
        storage.AccessKeySecret.CompanyId == storage.CompanyId && storage.SecretKeySecret.CompanyId == storage.CompanyId &&
        RemotePostgresStorage.NormalizedEndpoint(storage) == Endpoint && storage.HostKeyFingerprint == HostKeyFingerprint &&
        storage.Bucket == Bucket && (string.IsNullOrWhiteSpace(storage.Region) ? "us-east-1" : storage.Region) == Region &&
        storage.AccessKeySecret.EncryptedValue == AccessKeyCiphertext && storage.SecretKeySecret.EncryptedValue == SecretKeyCiphertext;
}

// External destinations a remote PostgreSQL archive may leave the server for: HTTPS S3, HTTPS Azure Blob or SFTP with a pinned host key.
public static class RemotePostgresStorage
{
    // Null when the destination is not admitted; otherwise the canonical endpoint (https URI or sftp://host:port).
    public static string? NormalizedEndpoint(StorageConfig storage)
    {
        try
        {
            switch (storage.Provider)
            {
                case StorageProvider.Local: return null;
                case StorageProvider.Azure:
                {
                    if (string.IsNullOrWhiteSpace(storage.Endpoint)) return "azure-public";
                    var uri = StorageEndpoints.AzureServiceUri(storage.Endpoint, "");
                    return uri.Scheme == "https" ? uri.AbsoluteUri.TrimEnd('/') : null;
                }
                case StorageProvider.Sftp:
                {
                    if (!StorageEndpoints.ValidHostKeyFingerprint(storage.HostKeyFingerprint)) return null;
                    var (host, port) = StorageEndpoints.SftpEndpoint(storage.Endpoint);
                    return $"sftp://{host}:{port}";
                }
                default:
                    return Uri.TryCreate(storage.Endpoint, UriKind.Absolute, out var s3) && s3.Scheme == "https" && s3.UserInfo.Length == 0 &&
                        s3.Query.Length == 0 && s3.Fragment.Length == 0 ? s3.AbsoluteUri.TrimEnd('/') : null;
            }
        }
        catch (ArgumentException) { return null; }
    }

    public static string? Host(string normalizedEndpoint) =>
        normalizedEndpoint == "azure-public" ? null : Uri.TryCreate(normalizedEndpoint, UriKind.Absolute, out var uri) ? uri.Host : null;
}

public sealed record RemotePostgresArchiveDto(Guid Id, Guid? BackupId, string Kind, string NativeName, string State,
    string ObjectKey, string BindingSha256, string? PlainSha256, string? CipherSha256, long? PlainBytes, long? CipherBytes, DateTime? VerifiedAtUtc);
public sealed record RemotePostgresProtectionDto(Guid Id, Guid StorageConfigId, string State, DateTime CreatedAt,
    DateTime? DispatchedAtUtc, DateTime? CheckedAtUtc, string? RuntimeContainerId, string? VolumeName,
    string? SystemIdentifier, int? Timeline, long? WalSegmentBytes, IReadOnlyList<RemotePostgresArchiveDto> Archives);
public sealed record RemotePostgresProtectionStorageDto(Guid Id, string Name);
public sealed record RemotePostgresProtectionsDto(bool Enabled, bool WorkerAvailable,
    IReadOnlyList<RemotePostgresProtectionStorageDto> Storages, IReadOnlyList<RemotePostgresProtectionDto> Items);
public sealed record ListRemotePostgresProtectionsQuery(Guid CompanyId, Guid UserId, Guid ServerId, Guid ProvisionId)
    : IRequest<RemotePostgresProtectionsDto>;
public sealed record RemotePostgresProtectionCommand(Guid CompanyId, Guid UserId, Guid ServerId, Guid ProvisionId,
    Guid ProtectionId, string Action, Guid? StorageConfigId = null, Guid? BackupId = null, bool Acknowledged = false)
    : IRequest<RemotePostgresProtectionDto>, IAuditableCommand
{
    public string ActionName => "server.postgresql.protection." + Action;
    public string EntityType => "RemotePostgresProtection";
    public Guid? EntityId => ProtectionId;
    public object? AuditMetadata => new { ServerId, ProvisionId, ProtectionId, StorageConfigId, BackupId, Acknowledged };
}

public sealed class RemotePostgresProtectionHandlers(IApplicationDbContext context, IServerAgentDbContext agents,
    IAuthorizationService authorization, IEncryptionService encryption, IConfiguration cfg,
    IRemotePostgresProtectionReconciler reconciler)
    : IRequestHandler<ListRemotePostgresProtectionsQuery, RemotePostgresProtectionsDto>,
      IRequestHandler<RemotePostgresProtectionCommand, RemotePostgresProtectionDto>
{
    public async Task<RemotePostgresProtectionsDto> Handle(ListRemotePostgresProtectionsQuery r, CancellationToken ct)
    {
        var source = await Authorize(r.CompanyId, r.UserId, r.ServerId, r.ProvisionId, ct);
        var rows = await agents.RemotePostgresProtections.AsNoTracking().Where(x => x.CompanyId == r.CompanyId &&
            x.ProvisionId == r.ProvisionId && x.ServerId == r.ServerId).OrderByDescending(x => x.CreatedAt).ToListAsync(ct);
        var storageRows = await context.StorageConfigs.AsNoTracking().Where(x => x.CompanyId == r.CompanyId &&
            x.ProjectId == source.ProjectId && x.IsActive && x.Provider != StorageProvider.Local)
            .Select(x => new { x.Id, x.Name, x.Endpoint, x.Provider, x.HostKeyFingerprint }).Take(100).ToListAsync(ct);
        var storages = storageRows.Where(x => RemotePostgresStorage.NormalizedEndpoint(new StorageConfig
            { Provider = x.Provider, Endpoint = x.Endpoint, HostKeyFingerprint = x.HostKeyFingerprint }) != null)
            .Select(x => new RemotePostgresProtectionStorageDto(x.Id, x.Name)).ToList();
        var result = new List<RemotePostgresProtectionDto>();
        foreach (var row in rows) result.Add(await Dto(row, ct));
        return new(Enabled(), await WorkerAvailable(ct), storages, result);
    }

    public async Task<RemotePostgresProtectionDto> Handle(RemotePostgresProtectionCommand r, CancellationToken ct)
    {
        var source = await Authorize(r.CompanyId, r.UserId, r.ServerId, r.ProvisionId, ct);
        var previous = await agents.RemotePostgresProtections.AsNoTracking().SingleOrDefaultAsync(x => x.Id == r.ProtectionId, ct);
        if (previous is not null && (previous.CompanyId != r.CompanyId || previous.ProvisionId != r.ProvisionId || previous.ServerId != r.ServerId)) throw Conflict();
        if (r.Action == "reconcile")
        {
            if (previous is null) throw Conflict();
            await reconciler.InspectAsync(r.CompanyId, r.ProtectionId, ct);
            return await Dto(await agents.RemotePostgresProtections.AsNoTracking().SingleAsync(x => x.Id == r.ProtectionId && x.CompanyId == r.CompanyId, ct), ct);
        }
        if (r.Action == "stop")
        {
            if (previous is null || !r.Acknowledged) throw Conflict();
            await reconciler.StopAsync(r.CompanyId, r.ProtectionId, ct);
            return await Dto(await agents.RemotePostgresProtections.AsNoTracking().SingleAsync(x => x.Id == r.ProtectionId && x.CompanyId == r.CompanyId, ct), ct);
        }
        if (r.Action == "queue" && previous is not null)
        {
            if (!r.Acknowledged || r.StorageConfigId != previous.StorageConfigId || previous.RequestedByUserId != r.UserId) throw Conflict();
            return await Dto(previous, ct);
        }
        if (r.Action is not ("queue" or "archive-backup") || !Enabled() || !r.Acknowledged || r.ProtectionId == Guid.Empty) throw Conflict();
        if (!await WorkerAvailable(ct)) throw new BusinessException(LocalizedText.Select(
            "Executor PostgreSQL indisponível. Nenhuma coleta ou cópia foi enfileirada.",
            "PostgreSQL worker unavailable. No collection or copy was queued."), "remote_postgres.protection_worker_unavailable");
        if (source.State != "ready" || source.CataloguedAtUtc is null || source.ContainerId is null || source.Port is null ||
            !await agents.ServerAgentBindings.AsNoTracking().AnyAsync(x => x.Id == source.BindingId && x.CompanyId == r.CompanyId &&
                x.ServerId == r.ServerId && x.AgentInstanceId == source.AgentInstanceId && x.Revision == source.BindingRevision && x.IsActive && x.State == "active", ct)) throw Conflict();
        if (r.Action == "archive-backup")
        {
            if (previous is null || previous.State != "collecting" || previous.SystemIdentifier is null || r.BackupId is null) throw Conflict();
            var backup = await agents.RemotePostgresBackups.AsNoTracking().SingleOrDefaultAsync(x => x.Id == r.BackupId &&
                x.CompanyId == r.CompanyId && x.ProvisionId == source.Id && x.ServerId == r.ServerId, ct);
            if (backup is null || backup.State != "completed" || backup.ManifestSha256 is null || backup.SourceContainerId != previous.SourceContainerId ||
                backup.Image != previous.Image || backup.CreatedAt < previous.DispatchedAtUtc) throw Conflict();
            if (backup.Major != "17") throw new BusinessException(LocalizedText.Select(
                "Este lote de cópia externa exige manifesto PostgreSQL 17 com identidade do cluster. Nenhuma cópia foi enfileirada.",
                "This external-copy release requires a PostgreSQL 17 manifest with cluster identity. No copy was queued."), "remote_postgres.protection_manifest_version_unsupported");
            if (backup.SizeBytes is null or <= 0 or > 503316480 || backup.FileCount is null or <= 0 or > 16384)
                throw new BusinessException(LocalizedText.Select(
                    "Este lote aceita backups físicos de até 480 MiB e 16.384 arquivos, com arquivo TAR limitado a 512 MiB. Nenhuma cópia foi enfileirada.",
                    "This release accepts physical backups up to 480 MiB and 16,384 files, with TAR archives limited to 512 MiB. No copy was queued."), "remote_postgres.protection_backup_size_unsupported");
            var native = backup.Id.ToString("N");
            if (!await agents.RemotePostgresArchives.AsNoTracking().AnyAsync(x => x.ProtectionId == previous.Id && x.Kind == "base_backup" && x.NativeName == native, ct))
            {
                agents.RemotePostgresArchives.Add(NewArchive(previous, "base_backup", native, backup.ManifestSha256, backup.Id));
                await agents.SaveChangesAsync(ct);
            }
            return await Dto(previous, ct);
        }
        if (r.StorageConfigId is null || await agents.RemotePostgresProtections.AsNoTracking().AnyAsync(x => x.CompanyId == r.CompanyId && x.ProvisionId == source.Id && x.State != "stopped", ct)) throw Conflict();
        var storage = await context.StorageConfigs.AsNoTracking().Include(x => x.AccessKeySecret).Include(x => x.SecretKeySecret)
            .SingleOrDefaultAsync(x => x.Id == r.StorageConfigId && x.CompanyId == r.CompanyId && x.ProjectId == source.ProjectId && x.IsActive, ct);
        var normalizedEndpoint = storage is null ? null : RemotePostgresStorage.NormalizedEndpoint(storage);
        if (storage is null || normalizedEndpoint is null || storage.AccessKeySecret?.CompanyId != r.CompanyId || storage.SecretKeySecret?.CompanyId != r.CompanyId ||
            storage.AccessKeySecret.IsActive != true || storage.SecretKeySecret.IsActive != true || string.IsNullOrWhiteSpace(storage.Bucket))
            throw new BusinessException(LocalizedText.Select("Selecione um storage externo do projeto (S3 ou Azure com HTTPS, ou SFTP com chave do host confirmada) e credenciais ativas. Nenhuma coleta foi criada.",
                "Select an external project storage (S3 or Azure over HTTPS, or SFTP with a confirmed host key) with active credentials. No collection was created."), "remote_postgres.protection_storage_invalid");
        var sourceHost = await context.Servers.AsNoTracking().Where(x => x.Id == r.ServerId && x.CompanyId == r.CompanyId).Select(x => x.Host).SingleAsync(ct);
        if (string.Equals(RemotePostgresStorage.Host(normalizedEndpoint), sourceHost, StringComparison.OrdinalIgnoreCase))
            throw new BusinessException(LocalizedText.Select("O endpoint externo não pode usar o mesmo host configurado para a origem PostgreSQL.",
                "The external endpoint cannot use the same configured host as the PostgreSQL source."), "remote_postgres.protection_storage_invalid");
        var key = RandomNumberGenerator.GetBytes(32);
        string encryptedKey;
        try { encryptedKey = encryption.Encrypt(Convert.ToBase64String(key)); }
        finally { CryptographicOperations.ZeroMemory(key); }
        var row = new RemotePostgresProtection
        {
            Id = r.ProtectionId, CompanyId = r.CompanyId, ProjectId = source.ProjectId, ProvisionId = source.Id,
            ServerId = r.ServerId, BindingId = source.BindingId, AgentInstanceId = source.AgentInstanceId,
            BindingRevision = source.BindingRevision, RequestedByUserId = r.UserId, StorageConfigId = storage.Id,
            SourceContainerId = source.ContainerId, SourcePort = source.Port.Value, Image = source.Image, Major = source.Major,
            EncryptedDataKey = encryptedKey, Revision = 1,
            StorageSnapshotJson = JsonSerializer.Serialize(new RemotePostgresStorageSnapshot(storage.Id, normalizedEndpoint,
                storage.Bucket, string.IsNullOrWhiteSpace(storage.Region) ? "us-east-1" : storage.Region, storage.AccessKeySecret.EncryptedValue, storage.SecretKeySecret.EncryptedValue,
                storage.Provider is StorageProvider.Azure or StorageProvider.Sftp ? storage.Provider : null, storage.HostKeyFingerprint))
        };
        agents.RemotePostgresProtections.Add(row);
        await agents.SaveChangesAsync(ct);
        return await Dto(row, ct);
    }

    public static RemotePostgresArchive NewArchive(RemotePostgresProtection protection, string kind, string name, string binding, Guid? backupId = null)
    {
        var identity = SHA256.HashData(Encoding.UTF8.GetBytes($"{protection.Id:N}/{kind}/{name}"));
        var id = new Guid(identity.AsSpan(0, 16));
        return new() { Id = id, CompanyId = protection.CompanyId, ProtectionId = protection.Id, BackupId = backupId,
            Kind = kind, NativeName = name, BindingSha256 = binding, Revision = 1,
            ObjectKey = $"remote-postgres/v1/{protection.CompanyId:N}/{protection.ProvisionId:N}/{protection.Id:N}/{kind}/{id:N}.aesgcm" };
    }

    private async Task<RemotePostgresProvision> Authorize(Guid company, Guid user, Guid server, Guid source, CancellationToken ct)
    {
        if (!await authorization.HasRoleAtLeastAsync(company, user, "admin", ct)) throw new ForbiddenException();
        return await agents.RemotePostgresProvisions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == source && x.CompanyId == company &&
            x.ServerId == server && x.IsActive && context.Projects.Any(p => p.Id == x.ProjectId && p.CompanyId == company && p.IsActive) &&
            context.Servers.Any(s => s.Id == server && s.CompanyId == company && s.IsActive), ct) ?? throw new ForbiddenException();
    }
    private async Task<RemotePostgresProtectionDto> Dto(RemotePostgresProtection row, CancellationToken ct)
    {
        var items = await agents.RemotePostgresArchives.AsNoTracking().Where(x => x.CompanyId == row.CompanyId && x.ProtectionId == row.Id)
            .OrderByDescending(x => x.CreatedAt).Take(100).Select(x => new RemotePostgresArchiveDto(x.Id, x.BackupId, x.Kind,
                x.NativeName, x.State, x.ObjectKey, x.BindingSha256, x.PlainSha256, x.CipherSha256, x.PlainBytes, x.CipherBytes, x.VerifiedAtUtc)).ToListAsync(ct);
        return new(row.Id, row.StorageConfigId, row.State, row.CreatedAt, row.DispatchedAtUtc, row.CheckedAtUtc,
            row.RuntimeContainerId, row.VolumeName, row.SystemIdentifier, row.Timeline, row.WalSegmentBytes, items);
    }
    private bool Enabled() => bool.TryParse(cfg["REMOTE_POSTGRES_PROTECTION_ENABLED"], out var value) && value;
    private async Task<bool> WorkerAvailable(CancellationToken ct) => await agents.RemotePostgresBackupWorkerHeartbeats.AsNoTracking()
        .AnyAsync(x => x.Id == 1 && x.SeenAtUtc >= DateTime.UtcNow.AddSeconds(-45), ct);
    private static BusinessException Conflict() => new(LocalizedText.Select(
        "Coleta ou cópia externa indisponível ou divergente. Preserve operações existentes e reconcilie sem repetir mutações.",
        "Collection or external copy unavailable or divergent. Preserve existing operations and reconcile without repeating mutations."), "remote_postgres.protection_conflict");
}
