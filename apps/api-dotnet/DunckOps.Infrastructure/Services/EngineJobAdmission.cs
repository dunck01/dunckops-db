using System.Globalization;
using System.Text.Json;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Infrastructure.Services;

public sealed class EngineJobAdmission(IEngineDbContext context, IAuthorizationService authorization,
    IEngineSourceRegistry sources, IEngineOperationRunner runner,
    IPhysicalSnapshotRunner snapshots, Microsoft.Extensions.Configuration.IConfiguration configuration) : IEngineJobAdmission
{
    public async Task ValidateDispatchAsync(EngineJobClaim claim, JsonElement parameters, CancellationToken ct)
    {
        var source = await context.EngineSources.AsNoTracking()
            .SingleOrDefaultAsync(x => x.CompanyId == claim.CompanyId && x.Id == claim.SourceId, ct)
            ?? throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Fonte não registrada.", "Source not registered."), "engine_source.not_registered");
        var host = await context.EngineHosts.AsNoTracking()
            .SingleOrDefaultAsync(x => x.CompanyId == claim.CompanyId && x.Id == source.HostId, ct)
            ?? throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Host da fonte não registrado.", "Source host not registered."), "engine_source.host_not_registered");
        if (claim.ServerAgentBindingId != host.ServerAgentBindingId ||
            claim.ServerAgentBindingId != null && claim.ServerId != host.ServerId)
            throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Vínculo do agente da execução difere do host registrado.", "Run agent binding differs from the registered host."), "server_agent.binding_mismatch");
        if (claim.ServerAgentBindingId is { } bindingId)
        {
            if (claim.ServerId is not { } serverId || claim.AgentInstanceId is not { } agentInstanceId || claim.BindingRevision is not { } revision || revision < 1)
                throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Vínculo do agente da execução incompleto.", "Run agent binding incomplete."), "server_agent.binding_mismatch");
            var binding = await context.ServerAgentBindings.AsNoTracking()
                .SingleOrDefaultAsync(b => b.CompanyId == claim.CompanyId && b.Id == bindingId && b.ServerId == serverId &&
                    b.IsActive && b.State == "active", ct)
                ?? throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Vínculo do agente remoto inativo ou pendente de reconciliação.", "Remote agent binding inactive or pending reconciliation."), "server_agent.binding_not_active");
            if (binding.AgentInstanceId != agentInstanceId || binding.Revision != revision)
                throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Vínculo do agente remoto mudou desde o enfileiramento.", "Remote agent binding changed since enqueueing."), "server_agent.binding_revision_mismatch");
        }

        await ValidateAsync(new(claim.CompanyId, claim.UserId, claim.SourceId, claim.Engine, claim.Operation,
            parameters, claim.StorageConfigId, claim.PublishRemote), ct);
    }

    public async Task ValidateAsync(EngineJobSubmission request, CancellationToken ct)
    {
        if (!await authorization.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", ct) ||
            !await context.Users.AsNoTracking().AnyAsync(item => item.Id == request.UserId &&
                item.IsActive && item.Status == UserStatus.Active, ct)) throw new ForbiddenException();
        _ = await context.Companies.AsNoTracking().FirstOrDefaultAsync(
            item => item.Id == request.CompanyId && item.IsActive, ct) ?? throw new ForbiddenException();
        var physical = request.Operation == "physical-snapshot" && request.Engine is "mysql" or "mariadb";
        var remoteRecovery = request.Operation == "recover-local";
        if (remoteRecovery)
        {
            var p = request.Parameters;
            if (p.ValueKind != JsonValueKind.Object || p.EnumerateObject().Count() != 2 ||
                !p.TryGetProperty("snapshotId", out var s) || !s.TryGetGuid(out var id) ||
                !p.TryGetProperty("replicaId", out var r) || !r.TryGetGuid(out var replicaId) || id == Guid.Empty || replicaId == Guid.Empty)
                throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Referência de recuperação inválida.", "Invalid recovery reference."));
            var snapshot = await context.EngineSnapshots.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == request.CompanyId &&
                x.SourceId == request.SourceId && x.Engine == request.Engine && (x.Id == id || x.SnapshotId == id) && x.State != "deleted" && x.State != "deleting", ct)
                ?? throw new ForbiddenException();
            if (!await context.EngineSnapshotReplicas.AsNoTracking().AnyAsync(x => x.CompanyId == request.CompanyId && x.Id == replicaId &&
                    x.SnapshotCatalogId == snapshot.Id && x.State == "published" && x.Encrypted, ct)) throw new ForbiddenException();
        }
        else if (physical)
        {
            var p = request.Parameters;
            var allowed = new HashSet<string>(StringComparer.Ordinal) { "sourceContainer", "username", "password", "allowBriefLocks" };
            if (p.ValueKind != JsonValueKind.Object || p.EnumerateObject().Count() != 4 ||
                !p.EnumerateObject().All(item => allowed.Remove(item.Name)) || allowed.Count != 0 ||
                !p.GetProperty("sourceContainer").TryGetString(out _) || !p.GetProperty("username").TryGetString(out _) ||
                !p.GetProperty("password").TryGetString(out _) || p.GetProperty("allowBriefLocks").ValueKind != JsonValueKind.True)
                throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Parâmetros de snapshot inválidos.", "Invalid snapshot parameters."));
            if (!snapshots.Enabled) throw new InvalidOperationException("physical_snapshots_disabled");
        }
        else if (request.Operation == "restore-into" || !EngineOperationRegistry.ValidParameters(request.Engine, request.Operation, request.Parameters))
            // restore-into is reserved for the restore-to-new-database job.
            throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Operação ou parâmetros inválidos.", "Invalid operation or parameters."));
        else if (!runner.Enabled && !EngineOperationRegistry.IsActorControl(request.Engine, request.Operation, request.Parameters))
            throw new InvalidOperationException("multi_engine_operations_disabled");

        var source = remoteRecovery ? await context.EngineSources.AsNoTracking().SingleAsync(x => x.Id == request.SourceId && x.CompanyId == request.CompanyId, ct)
            : await sources.RequireAsync(request.CompanyId, request.Engine, request.Parameters, request.Operation, ct, expectedSourceId: request.SourceId);
        var recovery = remoteRecovery || DunckOps.Application.Services.EngineSourceRegistry.IsRecovery(request.Engine, request.Operation, request.Parameters);
        if (source.Id != request.SourceId || !recovery && (source.State != "active" || !source.IsActive))
            throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Source não corresponde à operação.", "Source does not match the operation."), "engine_source.binding_mismatch");
        if (request.PublishRemote)
        {
            if (request.Operation is not ("physical-snapshot" or "snapshot"))
                throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Publicação remota suportada apenas para operações de snapshot.", "Remote publication is supported only for snapshot operations."));
            if (request.StorageConfigId == null)
                throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Storage obrigatório para publicação.", "Storage required for publication."));
        }
        if (request.StorageConfigId is { } storage && !await context.StorageConfigs.AsNoTracking()
                .AnyAsync(item => item.Id == storage && item.CompanyId == request.CompanyId &&
                    item.ProjectId == source.ProjectId && item.IsActive, ct))
            throw new ForbiddenException();
        if (EngineOperationRegistry.IsActorControl(request.Engine, request.Operation, request.Parameters)) return;
        if (request.Operation == "restore-pitr")
        {
            DateTimeOffset target;
            if (request.Engine == "mongodb" && request.Parameters.TryGetProperty("targetClusterTime", out var cluster) &&
                cluster.ValueKind == JsonValueKind.Object)
                target = DateTimeOffset.FromUnixTimeSeconds(cluster.GetProperty("seconds").GetUInt32());
            else
            {
                if (!request.Parameters.TryGetProperty("targetTimeUtc", out var timeProp) || timeProp.ValueKind != JsonValueKind.String ||
                    !DateTimeOffset.TryParse(timeProp.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out target) ||
                    target.Offset != TimeSpan.Zero)
                    throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Instante PITR UTC inválido.", "Invalid PITR UTC instant."));
            }
            if (target > DateTimeOffset.UtcNow)
                throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("O instante PITR não pode estar no futuro.", "The PITR instant cannot be in the future."));
        }
    }
}

file static class EngineJobJsonExtensions
{
    public static bool TryGetString(this JsonElement value, out string? text)
    {
        text = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        return !string.IsNullOrEmpty(text) && text.Length <= 4096 && !text.Any(char.IsControl);
    }
}
