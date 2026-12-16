using System.Text.Json;
using System.Text.RegularExpressions;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Services;

public sealed class EngineSourceRegistry(IEngineDbContext context, IEngineRegistrationAgent agent,
    ICompanyQuotaLock quotaLock) : IEngineSourceRegistry
{
    public async Task<EngineSource> RequireAsync(Guid companyId, string engine, JsonElement parameters, string operation,
        CancellationToken ct, Guid? expectedSourceId = null)
    {
        if (parameters.ValueKind != JsonValueKind.Object || !EngineOperationRegistry.Engines.Contains(engine, StringComparer.Ordinal) ||
            parameters.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != parameters.EnumerateObject().Count())
            throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Fonte inválida.", "Invalid source."));
        EngineSource? source = null;
        async Task Bind(Guid sourceId)
        {
            var candidate = await context.EngineSources.AsNoTracking().SingleOrDefaultAsync(s => s.CompanyId == companyId && s.Id == sourceId && s.Engine == engine, ct)
                ?? throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Fonte não registrada.", "Source not registered."), "engine_source.not_registered");
            if (source != null && source.Id != candidate.Id)
                throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Referências não pertencem à mesma fonte.", "References do not belong to the same source."), "engine_source.identity_mismatch");
            source = candidate;
        }
        if (expectedSourceId is { } explicitSourceId && explicitSourceId != Guid.Empty)
        {
            await Bind(explicitSourceId);
        }
        if (parameters.TryGetProperty("sourceId", out var catalogReference))
        {
            if (catalogReference.ValueKind != JsonValueKind.String || !catalogReference.TryGetGuid(out var id)) throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Fonte inválida.", "Invalid source."));
            await Bind(id);
        }
        if (parameters.TryGetProperty("snapshotId", out var snapshotReference))
        {
            if (snapshotReference.ValueKind != JsonValueKind.String || !snapshotReference.TryGetGuid(out var nativeId)) throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Snapshot inválido.", "Invalid snapshot."));
            var snapshot = await context.EngineSnapshots.AsNoTracking().SingleOrDefaultAsync(s => s.CompanyId == companyId && s.Engine == engine &&
                (s.SnapshotId == nativeId || s.Id == nativeId) && s.State != "deleting" && s.State != "deleted", ct)
                ?? throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Snapshot exige importação explícita no catálogo.", "Snapshot requires explicit import into the catalog."), "engine_source.snapshot_not_catalogued");
            await Bind(snapshot.SourceId);
        }
        foreach (var field in new[] { "collectionId", "restoreId" })
        {
            if (!parameters.TryGetProperty(field, out var actorReference)) continue;
            if (actorReference.ValueKind != JsonValueKind.String || !actorReference.TryGetGuid(out var actorId)) throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Actor inválido.", "Invalid actor."));
            var actor = await context.EngineActors.AsNoTracking().SingleOrDefaultAsync(a => a.CompanyId == companyId && a.Engine == engine && a.ActorId == actorId, ct);
            if (actor != null) await Bind(actor.SourceId);
            else
            {
                if (!IsStop(engine, operation, parameters))
                    throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Actor não registrado.", "Actor not registered."), "engine_source.actor_not_catalogued");
            }
        }
        if (parameters.TryGetProperty("sourceContainer", out var container))
        {
            if (container.ValueKind != JsonValueKind.String) throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Container inválido.", "Invalid container."));
            var containerText = container.GetString()!;
            var database = string.Empty;
            var scope = "instance";
            if (source != null)
            {
                var host = await context.EngineHosts.AsNoTracking().SingleOrDefaultAsync(h => h.CompanyId == companyId && h.Id == source.HostId, ct)
                    ?? throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Host da fonte não registrado.", "Source host not registered."), "engine_source.host_not_registered");
                var target = await ResolveHostTargetAsync(host, ct);
                var inspected = target != null
                    ? await agent.InspectAsync(target, containerText, engine, scope, database, ct)
                    : await agent.InspectAsync(companyId, containerText, engine, scope, database, ct);
                if (!string.Equals(inspected.AgentId, host.AgentId, StringComparison.Ordinal) ||
                    !string.Equals(inspected.ContainerId, source.ContainerId, StringComparison.Ordinal) ||
                    !string.Equals(database, source.DatabaseName, StringComparison.Ordinal))
                    throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Referências não pertencem à mesma fonte.", "References do not belong to the same source."), "engine_source.identity_mismatch");
            }
            else
            {
                var hasBoundHosts = await context.EngineHosts.AsNoTracking()
                    .AnyAsync(h => h.CompanyId == companyId && h.ServerAgentBindingId != null, ct);
                if (hasBoundHosts)
                {
                    if (!Regex.IsMatch(containerText, "\\A[a-f0-9]{64}\\z", RegexOptions.CultureInvariant))
                        throw new ForbiddenException("Fonte em ambiente multi-servidor exige sourceId ou containerId completo.", "engine_source.explicit_source_required");
                    var matches = await context.EngineSources.AsNoTracking()
                        .Where(s => s.CompanyId == companyId && s.Engine == engine && s.ContainerId == containerText && s.DatabaseName == database)
                        .Select(s => s.Id).Take(2).ToListAsync(ct);
                    if (matches.Count != 1)
                        throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Fonte não registrada ou ambígua.", "Source not registered or ambiguous."), "engine_source.not_registered");
                    await Bind(matches[0]);
                    var host = await context.EngineHosts.AsNoTracking().SingleOrDefaultAsync(h => h.CompanyId == companyId && h.Id == source!.HostId, ct)
                        ?? throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Host da fonte não registrado.", "Source host not registered."), "engine_source.host_not_registered");
                    var target = await ResolveHostTargetAsync(host, ct);
                    var inspected = target != null
                        ? await agent.InspectAsync(target, containerText, engine, scope, database, ct)
                        : await agent.InspectAsync(companyId, containerText, engine, scope, database, ct);
                    if (!string.Equals(inspected.AgentId, host.AgentId, StringComparison.Ordinal) ||
                        !string.Equals(inspected.ContainerId, source!.ContainerId, StringComparison.Ordinal))
                        throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Referências não pertencem à mesma fonte.", "References do not belong to the same source."), "engine_source.identity_mismatch");
                }
                else
                {
                    var inspected = await agent.InspectAsync(companyId, containerText, engine, scope, database, ct);
                    var hostId = await context.EngineHosts.AsNoTracking().Where(h => h.CompanyId == companyId && h.AgentId == inspected.AgentId).Select(h => (Guid?)h.Id).SingleOrDefaultAsync(ct);
                    var candidateId = await context.EngineSources.AsNoTracking().Where(s => s.CompanyId == companyId && s.HostId == hostId && s.Engine == engine &&
                        s.ContainerId == inspected.ContainerId && s.DatabaseName == database).Select(s => (Guid?)s.Id).SingleOrDefaultAsync(ct)
                        ?? throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Fonte não registrada.", "Source not registered."), "engine_source.not_registered");
                    await Bind(candidateId);
                }
            }
        }
        if (operation == "promote-standby" && parameters.TryGetProperty("targetContainer", out var targetProp))
        {
            var candidate = await context.EngineSources.AsNoTracking().SingleOrDefaultAsync(s => s.CompanyId == companyId && s.Engine == engine &&
                s.ContainerId == targetProp.GetString() && s.IsRestoreTarget, ct)
                ?? throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Destino não registrado.", "Destination not registered."), "engine_source.not_registered");
            await Bind(candidate.OriginSourceId ?? candidate.Id);
        }
        if (source == null)
        {
            // Legacy stop only: native endpoint must still verify company ownership.
            if (IsStop(engine, operation, parameters)) return new EngineSource { Id = Guid.Empty, CompanyId = companyId, Engine = engine };
            throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Fonte não registrada.", "Source not registered."), "engine_source.not_registered");
        }
        if ((!source.IsActive || source.State != "active") && !IsRecovery(engine, operation, parameters))
            throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Fonte inativa ou pendente de reconciliação.", "Source inactive or pending reconciliation."), "engine_source.inactive");
        await VerifySourceCurrentPeerAsync(source, ct);
        return source;
    }

    private async Task<ServerAgentExecutionTarget?> ResolveHostTargetAsync(EngineHost host, CancellationToken ct)
    {
        if (host.ServerAgentBindingId is { } bindingId)
        {
            if (host.ServerId is not { } serverId || serverId == Guid.Empty)
                throw new ForbiddenException("Host vinculado sem servidor valido.", "engine_source.host_binding_conflict");
            var binding = await context.ServerAgentBindings.AsNoTracking()
                .SingleOrDefaultAsync(b => b.CompanyId == host.CompanyId && b.Id == bindingId && b.ServerId == serverId &&
                    b.IsActive && b.State == "active", ct)
                ?? throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Vínculo do agente remoto inativo ou pendente de reconciliação.", "Remote agent binding inactive or pending reconciliation."), "server_agent.binding_not_active");
            return new ServerAgentExecutionTarget(host.CompanyId, serverId, binding.Id, binding.AgentInstanceId, binding.Revision);
        }

        if (host.ServerId is { } legacyServerId && legacyServerId != Guid.Empty &&
            await context.ServerAgentBindings.AsNoTracking()
                .AnyAsync(b => b.CompanyId == host.CompanyId && b.ServerId == legacyServerId && b.IsActive, ct))
        {
            throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Host legado exige reconciliação de vínculo de agente.", "Legacy host requires agent binding reconciliation."), "engine_source.host_binding_reconciliation_required");
        }

        return null;
    }

    private async Task VerifySourceCurrentPeerAsync(EngineSource source, CancellationToken ct)
    {
        var host = await context.EngineHosts.AsNoTracking().SingleOrDefaultAsync(h => h.CompanyId == source.CompanyId && h.Id == source.HostId, ct)
            ?? throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Host da fonte não registrado.", "Source host not registered."), "engine_source.host_not_registered");
        var target = await ResolveHostTargetAsync(host, ct);
        var current = target != null ? await agent.GetHostAsync(target, ct) : await agent.GetHostAsync(ct);
        if (!string.Equals(current.AgentId, host.AgentId, StringComparison.Ordinal))
            throw new ForbiddenException("Docker daemon atual difere do host registrado.", "engine_source.host_identity_mismatch");
    }

    public static bool IsStop(string engine, string operation, JsonElement p) =>
        engine is "mysql" or "mariadb" or "mongodb" or "cassandra" && operation == "stop-log-collection";

    public static bool IsRecovery(string engine, string operation, JsonElement p) =>
        operation is "verify-restore" or "restore" or "restore-pitr" or "promote-standby" ||
        EngineOperationRegistry.IsActorControl(engine, operation, p);

    public async Task<EngineSource> ReserveAsync(Guid companyId, Guid sourceId, string targetContainerId, string databaseName,
        CancellationToken ct, Guid? ownerExecutionId = null)
    {
        var source = await context.EngineSources.AsNoTracking().SingleOrDefaultAsync(s => s.CompanyId == companyId && s.Id == sourceId, ct)
            ?? throw new ForbiddenException();
        await VerifySourceCurrentPeerAsync(source, ct);
        if (targetContainerId == source.ContainerId) throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Destino não pode ser a própria origem.", "Destination cannot be the source itself."));
        await using var lease = await quotaLock.AcquireAsync(companyId, ct);
        if (ownerExecutionId is { } owner && !await context.EngineOperationExecutions.AsNoTracking().AnyAsync(x =>
                x.Id == owner && x.CompanyId == companyId && x.SourceId == sourceId && x.ProjectId == source.ProjectId &&
                x.Engine == source.Engine && x.State == "reserving" && x.NativeDispatchedAtUtc == null, ct))
            throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Owner da reserva inválido.", "Invalid reservation owner."), "engine_source.reservation_owner_invalid");
        if (string.IsNullOrWhiteSpace(targetContainerId) || targetContainerId.Length > 256 || targetContainerId.Any(char.IsControl) ||
            databaseName.Length != 0) throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Identidade do destino inválida.", "Invalid destination identity."));
        var existing = await context.EngineSources.SingleOrDefaultAsync(s => s.CompanyId == companyId && s.HostId == source.HostId &&
            s.Engine == source.Engine && s.ContainerId == targetContainerId && s.DatabaseName == databaseName, ct);
        if (existing != null)
        {
            var staleOwner = existing.ReservationOwnerExecutionId is { } oldOwner && await context.EngineOperationExecutions.AsNoTracking()
                .AnyAsync(x => x.Id == oldOwner && x.CompanyId == companyId && (x.State == "completed" || x.State == "failed" || x.State == "cancelled"), ct);
            if (existing.IsRestoreTarget && existing.OriginSourceId == sourceId && existing.IsActive && existing.State == "active"
                && (existing.ReservationOwnerExecutionId == null || staleOwner) && ownerExecutionId != null
                && !await context.EngineOperationExecutions.AsNoTracking().AnyAsync(e => e.CompanyId == companyId
                    && e.TargetReservationSourceId == existing.Id && e.NativeDispatchedAtUtc != null
                    && e.State != "completed" && e.State != "failed" && e.State != "cancelled", ct))
            {
                existing.ReservationOwnerExecutionId = ownerExecutionId;
                existing.State = "reserved";
                await context.SaveChangesAsync(ct);
                await lease.CommitAsync(ct);
                return existing;
            }
            if (existing.ReservationOwnerExecutionId != ownerExecutionId &&
                (existing.ReservationOwnerExecutionId != null || ownerExecutionId != null) && existing.IsRestoreTarget)
                throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Reserva pertence a outra execução.", "Reservation belongs to another run."), "engine_source.target_conflict");
            if (existing.ReservationOwnerExecutionId != null && ownerExecutionId == null && existing.State != "active")
                throw new ForbiddenException("Reserva pertence a job pendente.", "engine_source.target_conflict");
            if (!existing.IsRestoreTarget && existing.IsActive && existing.State == "active" && existing.Id != sourceId && existing.ProjectId == source.ProjectId)
            {
                // Already registered target occupies its own unit; never charge it twice.
                await lease.CommitAsync(ct);
                return existing;
            }
            if (!existing.IsRestoreTarget || existing.OriginSourceId != sourceId || !existing.IsActive)
                throw new ForbiddenException("Destino ocupado.", "engine_source.target_conflict");
            await lease.CommitAsync(ct);
            return existing;
        }
        _ = await context.Companies.AsNoTracking().SingleAsync(c => c.Id == companyId && c.IsActive, ct);
        var reservation = new EngineSource
        {
            CompanyId = companyId, ProjectId = source.ProjectId, HostId = source.HostId, Engine = source.Engine,
            ContainerId = targetContainerId, DatabaseName = databaseName, Scope = source.Scope, Name = $"restore-{Guid.NewGuid():N}",
            StorageConfigId = source.StorageConfigId, State = "reserved", IsRestoreTarget = true, OriginSourceId = source.Id,
            ReservationOwnerExecutionId = ownerExecutionId
        };
        context.EngineSources.Add(reservation);
        await context.SaveChangesAsync(ct);
        await lease.CommitAsync(ct);
        return reservation;
    }

    public async Task FinalizeAsync(Guid companyId, Guid reservationSourceId, string containerId, CancellationToken ct)
    {
        await using var lease = await quotaLock.AcquireAsync(companyId, ct);
        var source = await context.EngineSources.SingleOrDefaultAsync(s => s.CompanyId == companyId && s.Id == reservationSourceId, ct)
            ?? throw new ForbiddenException();
        if (!source.IsActive || source.ContainerId != containerId && (!source.IsRestoreTarget ||
            Regex.IsMatch(source.ContainerId, "\\A[a-f0-9]{64}\\z", RegexOptions.CultureInvariant)))
            throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Reserva não pode trocar identidade ativa.", "Reservation cannot change an active identity."), "engine_source.target_conflict");
        if (!Regex.IsMatch(containerId, "\\A[a-f0-9]{64}\\z", RegexOptions.CultureInvariant)) throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Container completo obrigatório.", "Full container id required."));
        var host = await context.EngineHosts.AsNoTracking().SingleAsync(h => h.CompanyId == companyId && h.Id == source.HostId, ct);
        var target = await ResolveHostTargetAsync(host, ct);
        var purpose = source.IsRestoreTarget ? "restore-target" : "source";
        var inspected = target != null
            ? await agent.InspectAsync(target, containerId, source.Engine, source.Scope, source.DatabaseName, ct, purpose: purpose)
            : await agent.InspectAsync(companyId, containerId, source.Engine, source.Scope, source.DatabaseName, ct, purpose: purpose);
        if (inspected.AgentId != host.AgentId || inspected.ContainerId != containerId) throw new ForbiddenException();
        source.ContainerId = containerId;
        source.State = "active";
        source.Activate();
        source.ReservationOwnerExecutionId = null;
        source.MarkAsUpdated();
        await context.SaveChangesAsync(ct);
        await lease.CommitAsync(ct);
    }

    public async Task ReconcileAsync(Guid companyId, Guid reservationSourceId, CancellationToken ct)
    {
        await using var lease = await quotaLock.AcquireAsync(companyId, ct);
        var source = await context.EngineSources.SingleOrDefaultAsync(s => s.CompanyId == companyId && s.Id == reservationSourceId, ct)
            ?? throw new ForbiddenException();
        // Unknown native completion cannot release the reservation.
        source.State = "reconciliation_required";
        source.MarkAsUpdated();
        await context.SaveChangesAsync(ct);
        await lease.CommitAsync(ct);
    }
}
