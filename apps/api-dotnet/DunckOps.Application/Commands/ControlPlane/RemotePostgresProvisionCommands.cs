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

public sealed record RemotePostgresProvisionDto(Guid Id, Guid ProjectId, string Name, string State,
    string Major, string? ContainerId, int? Port, DateTime? CataloguedAtUtc = null,
    RemotePostgresInspection? Inspection = null);
public sealed record ReserveRemotePostgresCommand(Guid CompanyId, Guid UserId, Guid ServerId, Guid OperationId,
    Guid ProjectId, string Name) : IRequest<RemotePostgresProvisionDto>, IQuotaMutationCommand, IAuditableCommand
{
    public string ActionName => "server.postgresql.reserve";
    public string EntityType => "RemotePostgresProvision";
    public Guid? EntityId => OperationId;
    public object? AuditMetadata => new { ServerId, ProjectId, OperationId };
    public object? AuditResultMetadata(object? response) => response is RemotePostgresProvisionDto x ? new { x.State } : null;
}
public sealed record RunRemotePostgresCommand(Guid CompanyId, Guid UserId, Guid ServerId, Guid OperationId,
    bool InspectOnly, bool IncludeSchema = false) : IRequest<RemotePostgresProvisionDto>, IAuditableCommand
{
    public string ActionName => InspectOnly ? "server.postgresql.reconcile" : "server.postgresql.execute";
    public string EntityType => "RemotePostgresProvision";
    public Guid? EntityId => OperationId;
    public object? AuditMetadata => new { ServerId, OperationId, InspectOnly, IncludeSchema };
    public object? AuditResultMetadata(object? response) => response is RemotePostgresProvisionDto x ? new { x.State } : null;
}
public sealed record ListRemotePostgresQuery(Guid CompanyId, Guid UserId, Guid ServerId)
    : IRequest<IReadOnlyList<RemotePostgresProvisionDto>>;

public sealed class RemotePostgresProvisionHandlers(IApplicationDbContext context, IServerAgentDbContext agents,
    IAuthorizationService authorization, IEncryptionService encryption,
    IConfiguration configuration, IRemotePostgresProvisioner provisioner)
    : IRequestHandler<ReserveRemotePostgresCommand, RemotePostgresProvisionDto>,
      IRequestHandler<RunRemotePostgresCommand, RemotePostgresProvisionDto>,
      IRequestHandler<ListRemotePostgresQuery, IReadOnlyList<RemotePostgresProvisionDto>>
{
    public async Task<RemotePostgresProvisionDto> Handle(ReserveRemotePostgresCommand r, CancellationToken ct)
    {
        await Authorize(r.CompanyId, r.UserId, r.ServerId, ct);
        Enabled();
        var existing = await agents.RemotePostgresProvisions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == r.OperationId, ct);
        if (existing is not null)
        {
            if (existing.CompanyId != r.CompanyId || existing.ServerId != r.ServerId || existing.ProjectId != r.ProjectId ||
                existing.RequestedByUserId != r.UserId || existing.Name != r.Name) throw Conflict();
            return Dto(existing);
        }
        if (r.OperationId == Guid.Empty || !Regex.IsMatch(r.Name ?? "", @"\A[a-z][a-z0-9_]{0,62}\z") ||
            !await context.Projects.AsNoTracking().AnyAsync(x => x.Id == r.ProjectId && x.CompanyId == r.CompanyId && x.IsActive, ct))
            throw new BusinessException(LocalizedText.Select("Informe um projeto ativo e nome PostgreSQL com letras minúsculas, números ou sublinhado (até 63 caracteres).",
                "Provide an active project and a PostgreSQL name with lowercase letters, digits or underscores (up to 63 characters)."), "remote_postgres.invalid_request");
        var binding = await agents.ServerAgentBindings.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == r.CompanyId &&
            x.ServerId == r.ServerId && x.IsActive && x.State == "active", ct) ?? throw Conflict();
        _ = await context.Companies.SingleAsync(x => x.Id == r.CompanyId && x.IsActive, ct);
        var image = configuration["REMOTE_POSTGRES_APPROVED_IMAGE"] ?? "";
        var major = configuration["REMOTE_POSTGRES_APPROVED_MAJOR"] ?? "";
        if (!Regex.IsMatch(image, @"\A(?:docker.io/library/)?postgres@sha256:[0-9a-f]{64}\z") || major is not ("16" or "17"))
            throw new BusinessException(LocalizedText.Select("Configure uma imagem PostgreSQL aprovada por digest antes de reservar o banco remoto.",
                "Configure an approved PostgreSQL image by digest before reserving the remote database."), "remote_postgres.image_unconfigured");
        if (await agents.RemotePostgresProvisions.AsNoTracking().AnyAsync(x => x.CompanyId == r.CompanyId &&
            x.ServerId == r.ServerId && x.Name == r.Name, ct)) throw Conflict();
        var op = new RemotePostgresProvision
        {
            Id = r.OperationId, CompanyId = r.CompanyId, ProjectId = r.ProjectId, ServerId = r.ServerId,
            BindingId = binding.Id, AgentInstanceId = binding.AgentInstanceId, BindingRevision = binding.Revision,
            RequestedByUserId = r.UserId, Name = r.Name!, Image = image, Major = major,
            EncryptedPassword = encryption.Encrypt(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)))
        };
        agents.RemotePostgresProvisions.Add(op);
        await agents.SaveChangesAsync(ct); // Quota behavior commits this reservation; no remote I/O here.
        return Dto(op);
    }

    public async Task<RemotePostgresProvisionDto> Handle(RunRemotePostgresCommand r, CancellationToken ct)
    {
        await Authorize(r.CompanyId, r.UserId, r.ServerId, ct);
        Enabled();
        var op = await agents.RemotePostgresProvisions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == r.OperationId &&
            x.CompanyId == r.CompanyId && x.ServerId == r.ServerId, ct) ?? throw Conflict();
        if ((!r.InspectOnly && op.RequestedByUserId != r.UserId) || !await context.Projects.AsNoTracking().AnyAsync(x => x.Id == op.ProjectId &&
            x.CompanyId == op.CompanyId && x.IsActive, ct)) throw new ForbiddenException();
        if (r.IncludeSchema && (!r.InspectOnly || op.CataloguedAtUtc is null)) throw Conflict();
        if (!await agents.ServerAgentBindings.AsNoTracking().AnyAsync(x => x.Id == op.BindingId && x.CompanyId == op.CompanyId &&
            x.ServerId == op.ServerId && x.AgentInstanceId == op.AgentInstanceId && x.Revision == op.BindingRevision && x.State == "active" && x.IsActive, ct))
            throw Conflict();
        if (r.InspectOnly && op.State == "reserved") return Dto(op);
        if (!r.InspectOnly)
        {
            // Autocommitted compare-and-swap BEFORE remote I/O. Never wrap this command in quota/transaction behavior.
            if (op.State != "reserved") return Dto(op);
            var claimed = await agents.RemotePostgresProvisions.Where(x => x.Id == op.Id && x.CompanyId == op.CompanyId &&
                x.State == "reserved" && x.Revision == op.Revision).ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.State, "dispatching").SetProperty(x => x.DispatchedAtUtc, DateTime.UtcNow)
                    .SetProperty(x => x.Revision, x => x.Revision + 1), ct);
            if (claimed != 1) return Dto(await Reload(op.Id, ct));
            op = await Reload(op.Id, ct);
        }
        RemotePostgresProof? proof = null;
        try
        {
            proof = await provisioner.ExecuteAsync(new(new(op.CompanyId, op.ServerId, op.BindingId, op.AgentInstanceId,
                op.BindingRevision), op.Id, op.ProjectId, op.Name, op.Image, op.Major, encryption.Decrypt(op.EncryptedPassword), r.IncludeSchema), r.InspectOnly, ct);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // No exception text or provider response crosses the API boundary. No automatic remote retry or cleanup.
            Console.Error.WriteLine($"[remote-postgres] operation={op.Id:D} failureType={ex.GetType().Name}");
        }
        using var persist = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var verified = proof is not null && proof.OperationId == op.Id && proof.Major == op.Major &&
            Regex.IsMatch(proof.ContainerId ?? "", @"\A[0-9a-f]{64}\z") && proof.Port is > 0 and <= 65535 &&
            (op.ContainerId is null || op.ContainerId == proof.ContainerId) && (op.Port is null || op.Port == proof.Port);
        var schemaVerified = proof?.Inspection is { } details && details.Database == op.Name && details.User == "postgres" &&
                details.Version is { Length: > 0 and <= 128 } && details.Schemas is { Count: <= 100 } &&
                details.Schemas.All(x => x is not null && x.Name is { Length: > 0 and <= 63 } && x.TableCount >= 0) &&
                details.Schemas.Select(x => x.Name).Distinct(StringComparer.Ordinal).Count() == details.Schemas.Count;
        // Older agents can prove readiness without supporting schema inspection. Do not mistake a missing
        // optional capability for a failed database, nor present an unverified schema response as success.
        if (r.IncludeSchema && proof?.Inspection is not null) verified = verified && schemaVerified;
        await agents.RemotePostgresProvisions.Where(x => x.Id == op.Id && x.CompanyId == op.CompanyId && x.Revision == op.Revision)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, verified ? "ready" : "reconciliation_required")
                .SetProperty(x => x.ContainerId, verified ? proof!.ContainerId : op.ContainerId)
                .SetProperty(x => x.Port, verified ? proof!.Port : op.Port)
                .SetProperty(x => x.Revision, x => x.Revision + 1), persist.Token);
        var current = await Reload(op.Id, persist.Token);
        return Dto(current) with { Inspection = verified && schemaVerified && current.State == "ready" && r.IncludeSchema ? proof!.Inspection : null };
    }

    public async Task<IReadOnlyList<RemotePostgresProvisionDto>> Handle(ListRemotePostgresQuery r, CancellationToken ct)
    {
        await Authorize(r.CompanyId, r.UserId, r.ServerId, ct);
        return await agents.RemotePostgresProvisions.AsNoTracking().Where(x => x.CompanyId == r.CompanyId && x.ServerId == r.ServerId)
            .OrderByDescending(x => x.CreatedAt).Select(x => new RemotePostgresProvisionDto(x.Id, x.ProjectId, x.Name, x.State,
                x.Major, x.ContainerId, x.Port, x.CataloguedAtUtc, null)).ToListAsync(ct);
    }

    private async Task Authorize(Guid company, Guid user, Guid server, CancellationToken ct)
    {
        if (!await authorization.HasRoleAtLeastAsync(company, user, "admin", ct) ||
            !await context.Servers.AsNoTracking().AnyAsync(x => x.Id == server && x.CompanyId == company && x.IsActive, ct))
            throw new ForbiddenException();
    }
    private void Enabled()
    {
        if (!bool.TryParse(configuration["REMOTE_POSTGRES_PROVISIONING_ENABLED"], out var enabled) || !enabled)
            throw new BusinessException(LocalizedText.Select("Provisionamento PostgreSQL remoto desabilitado.",
                "Remote PostgreSQL provisioning is disabled."), "remote_postgres.disabled");
    }
    private Task<RemotePostgresProvision> Reload(Guid id, CancellationToken ct) =>
        agents.RemotePostgresProvisions.AsNoTracking().SingleAsync(x => x.Id == id, ct);
    private static RemotePostgresProvisionDto Dto(RemotePostgresProvision x) => new(x.Id, x.ProjectId, x.Name, x.State, x.Major, x.ContainerId, x.Port, x.CataloguedAtUtc);
    private static BusinessException Conflict() => new(LocalizedText.Select("Reserva PostgreSQL remoto indisponível ou divergente. Preserve os recursos e consulte o estado.",
        "Remote PostgreSQL reservation is unavailable or divergent. Preserve resources and inspect its state."), "remote_postgres.reservation_conflict");
}
