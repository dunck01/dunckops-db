using System.Text.Json;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using DunckOps.Application.Services;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Application.Commands.EngineOperations;

public sealed record ExecuteEngineOperationCommand(Guid CompanyId, Guid UserId, string Engine, string Operation, JsonElement Parameters)
    : IRequest<EngineOperationResponse>, IAuditableCommand
{
    public string ActionName => "engine_operation.execute";
    public string EntityType => "EngineOperation";
    public Guid? EntityId => null;
    public object AuditMetadata => new { Engine, Operation };
    public override string ToString() => $"ExecuteEngineOperationCommand {{ Engine = {Engine}, Operation = {Operation} }}";
}
public sealed record GetEngineOperationCapabilitiesQuery(Guid CompanyId, Guid UserId) : IRequest<IReadOnlyList<EngineOperationCapability>>;
public sealed record GetEngineOperationSourcesQuery(Guid CompanyId, Guid UserId) : IRequest<IReadOnlyList<EngineOperationSource>>;

public sealed class EngineOperationHandlers(IEngineDbContext context, IAuthorizationService authorization, IEngineOperationRunner runner, IDockerAgentRunner docker, IConfiguration configuration,
    IEngineSourceRegistry sources, IEngineRegistrationAgent registrationAgent, ICompanyQuotaLock quotaLock, IEngineJobPersistence persistence)
    : IRequestHandler<ExecuteEngineOperationCommand, EngineOperationResponse>,
      IRequestHandler<GetEngineOperationCapabilitiesQuery, IReadOnlyList<EngineOperationCapability>>,
      IRequestHandler<GetEngineOperationSourcesQuery, IReadOnlyList<EngineOperationSource>>
{
    private async Task<Company> Authorize(Guid companyId, Guid userId, CancellationToken ct)
    {
        if (!await authorization.HasRoleAtLeastAsync(companyId, userId, "admin", ct) ||
            !await context.Users.AsNoTracking().AnyAsync(u => u.Id == userId && u.IsActive && u.Status == UserStatus.Active, ct))
            throw new ForbiddenException();
        return await context.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == companyId && c.IsActive, ct)
            ?? throw new ForbiddenException();
    }

    private async Task<ServerAgentExecutionTarget?> ResolveSourceTargetAsync(EngineSource source, CancellationToken ct)
    {
        if (source.Id == Guid.Empty || source.HostId == Guid.Empty) return null;
        var host = await context.EngineHosts.AsNoTracking()
            .SingleOrDefaultAsync(h => h.CompanyId == source.CompanyId && h.Id == source.HostId, ct);
        if (host is null) return null;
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
        return null;
    }

    public async Task<EngineOperationResponse> Handle(ExecuteEngineOperationCommand request, CancellationToken ct)
    {
        _ = await Authorize(request.CompanyId, request.UserId, ct);
        // restore-into writes into a destination database: only the restore job (new empty database) may run it.
        if (request.Operation == "restore-into")
            throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Engine, operação ou parâmetros inválidos.", "Invalid engine, operation or parameters."));
        if (!EngineOperationRegistry.ValidParameters(request.Engine, request.Operation, request.Parameters))
            throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Engine, operação ou parâmetros inválidos.", "Invalid engine, operation or parameters."));
        var actorControl = EngineOperationRegistry.IsActorControl(request.Engine, request.Operation, request.Parameters);
        var source = await sources.RequireAsync(request.CompanyId, request.Engine, request.Parameters, request.Operation, ct);
        var target = await ResolveSourceTargetAsync(source, ct);
        var nativeParameters = request.Parameters.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal);
        if (nativeParameters.ContainsKey("sourceContainer")) nativeParameters["sourceContainer"] = JsonSerializer.SerializeToElement(source.ContainerId);
        if (nativeParameters.TryGetValue("snapshotId", out var snapshotReference))
        {
            var snapshotId = snapshotReference.GetGuid();
            var snapshot = await context.EngineSnapshots.AsNoTracking().SingleAsync(s => s.CompanyId == request.CompanyId && s.Engine == request.Engine &&
                s.SourceId == source.Id && (s.Id == snapshotId || s.SnapshotId == snapshotId), ct);
            nativeParameters["snapshotId"] = JsonSerializer.SerializeToElement(snapshot.SnapshotId);
        }
        if (request.Operation == "restore-pitr" && !actorControl)
        {
            DateTimeOffset pitrTarget;
            if (request.Engine == "mongodb" && request.Parameters.TryGetProperty("targetClusterTime", out var cluster) && cluster.ValueKind == JsonValueKind.Object)
                pitrTarget = DateTimeOffset.FromUnixTimeSeconds(cluster.GetProperty("seconds").GetUInt32());
            else if (!DateTimeOffset.TryParse(request.Parameters.GetProperty("targetTimeUtc").GetString(),
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out pitrTarget) || pitrTarget.Offset != TimeSpan.Zero)
                throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Instante PITR UTC inválido.", "Invalid PITR UTC instant."));
            if (pitrTarget > DateTimeOffset.UtcNow)
                throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("O instante PITR não pode estar no futuro.", "The PITR instant cannot be in the future."));
        }
        var id = Guid.NewGuid();
        if (!runner.Enabled && !actorControl)
            return new(503, new(id, request.Engine, request.Operation, "disabled",
                JsonSerializer.SerializeToElement(new { code = "multi_engine_operations_disabled" })));
        EngineSource? reservation = null;
        var retainedMySql = request.Engine is "mysql" or "mariadb" &&
            (request.Operation == "configure-standby" || request.Operation is "restore" or "restore-pitr" && request.Parameters.TryGetProperty("keepTarget", out var keep) && keep.ValueKind == JsonValueKind.True);
        var retainedMongo = request.Engine == "mongodb" && request.Operation == "configure-standby";
        string? targetId = null;
        if (retainedMySql) reservation = await sources.ReserveAsync(request.CompanyId, source.Id, $"pending:{id:D}", "", ct);
        else if (retainedMongo)
        {
            var database = "";
            var scope = "instance";
            var purpose = "source";
            var inspection = target != null
                ? await registrationAgent.InspectAsync(target, request.Parameters.GetProperty("targetContainer").GetString()!, request.Engine, scope, database, ct, purpose: purpose)
                : await registrationAgent.InspectAsync(request.CompanyId, request.Parameters.GetProperty("targetContainer").GetString()!, request.Engine, scope, database, ct, purpose: purpose);
            var host = await context.EngineHosts.AsNoTracking().SingleAsync(h => h.CompanyId == request.CompanyId && h.Id == source.HostId, ct);
            if (host.AgentId != inspection.AgentId) throw new ForbiddenException("Destino fora do host registrado.");
            targetId = inspection.ContainerId;
            nativeParameters["targetContainer"] = JsonSerializer.SerializeToElement(targetId);
            reservation = await sources.ReserveAsync(request.CompanyId, source.Id, targetId, database, ct);
        }
        var startsCollector = request.Operation == "start-log-collection" && request.Engine is "mysql" or "mariadb" or "mongodb" or "cassandra";
        // collection-status only reads the chain index: no lease, or a manual status check would block deleting the database.
        var leasesSnapshot = !startsCollector && !actorControl && reservation == null && request.Operation != "collection-status" && request.Parameters.TryGetProperty("snapshotId", out _);
        if (leasesSnapshot) await persistence.ReserveOperationLeaseAsync(request.CompanyId, source.Id, id, request.Engine,
            request.Parameters.GetProperty("snapshotId").GetGuid(), ct);
        if (startsCollector) await persistence.ReserveCollectorAsync(request.CompanyId, source.Id, id, request.Engine, request.Parameters.GetProperty("snapshotId").GetGuid(), ct);
        try
        {
            var response = await runner.ExecuteAsync(request.Engine, request.Operation,
                new(request.CompanyId, id, JsonSerializer.SerializeToElement(nativeParameters)) { Target = target }, ct);
            await EngineRestoreValidationRecorder.RecordAsync(context, request.CompanyId, source.Id,
                request.Engine, request.Operation, response, CancellationToken.None);
            if (leasesSnapshot && response.StatusCode is >= 200 and < 300 && response.Result.OperationId == id &&
                response.Result.Engine == request.Engine && response.Result.Operation == request.Operation &&
                response.Result.State is "completed" or "validated" or "restore_validated" or "restored_online" &&
                !(response.Result.Details.TryGetProperty("completionUnknown", out var unknown) && unknown.ValueKind == JsonValueKind.True))
                await persistence.ReleaseOperationLeaseAsync(request.CompanyId, id, CancellationToken.None);
            if (startsCollector) await persistence.ConfirmCollectorAsync(request.CompanyId, source.Id, id, request.Engine, response, CancellationToken.None);
            if (actorControl && await ReconcileActorAsync(request, source, response, target, CancellationToken.None) is { } terminal)
                // The agent refused the stop, but the chain's own index proves the collector already ended: report that, not an error.
                return new(200, new(id, request.Engine, request.Operation, terminal,
                    JsonSerializer.SerializeToElement(new { collectionId = request.Parameters.GetProperty("collectionId").GetGuid(), code = "collector_already_terminal" })));
            if (reservation != null)
            {
                if (response.StatusCode is >= 200 and < 300)
                {
                    if (retainedMySql && response.Result.Details.TryGetProperty("targetContainerId", out var targetProp) && targetProp.ValueKind == JsonValueKind.String)
                        targetId = targetProp.GetString();
                    if (targetId != null) await sources.FinalizeAsync(request.CompanyId, reservation.Id, targetId, ct);
                    else await sources.ReconcileAsync(request.CompanyId, reservation.Id, ct);
                }
                else await sources.ReconcileAsync(request.CompanyId, reservation.Id, ct);
            }
            return response;
        }
        catch
        {
            if (startsCollector) await persistence.ConfirmCollectorAsync(request.CompanyId, source.Id, id, request.Engine, null, CancellationToken.None);
            if (actorControl && EngineSourceRegistry.IsStop(request.Engine, request.Operation, request.Parameters))
                await ReconcileActorAsync(request, source, null, target, CancellationToken.None);
            if (reservation != null) await sources.ReconcileAsync(request.CompanyId, reservation.Id, CancellationToken.None);
            throw;
        }
    }

    // Returns the terminal state proven by the chain index when the stop itself was not verified; null otherwise.
    private async Task<string?> ReconcileActorAsync(ExecuteEngineOperationCommand request, EngineSource source,
        EngineOperationResponse? response, ServerAgentExecutionTarget? target, CancellationToken ct)
    {
        var actorId = request.Parameters.GetProperty("collectionId").GetGuid();
        // 409 busy: the agent refused before acting (operation gate held). The actor keeps its real state.
        if (response is { StatusCode: 409 } && response.Result.State == "rejected") return null;
        var verified = response is { StatusCode: >= 200 and < 300 } &&
            response.Result.Engine == request.Engine && response.Result.Operation == request.Operation &&
            response.Result.Details.ValueKind == JsonValueKind.Object &&
            !(response.Result.Details.TryGetProperty("completionUnknown", out var unknown) && unknown.ValueKind == JsonValueKind.True);
        // A Cassandra admission refusal is raised by the agent before any collector exists: definitive, not uncertain.
        var admissionRefused = request.Engine == "cassandra" && response is { StatusCode: 422 } && response.Result.State == "rejected" &&
            response.Result.Details.ValueKind == JsonValueKind.Object && response.Result.Details.TryGetProperty("code", out var refusal) &&
            refusal.ValueKind == JsonValueKind.String && DunckOps.Application.Common.Helpers.CassandraOperationErrors.AdmissionRefusal(refusal.GetString());
        var state = verified && response!.Result.State is "stopped" or "running" or "collecting" or "standby" or "waiting_for_delay"
            ? response.Result.State : request.Engine == "cassandra" && (verified && response!.Result.State == "failed" || admissionRefused)
            ? "failed" : "completion_unknown";
        string? proven = null;
        // A refused or uncertain binlog/oplog stop (e.g. collector container already removed after a DDL ended the chain)
        // must not turn a finished chain into "completion_unknown": ask the chain index, as protection renewal does.
        if (state == "completion_unknown" && request.Engine is "mysql" or "mariadb" or "mongodb" && request.Operation == "stop-log-collection")
        {
            var nativeSnapshot = await (from actor in context.EngineActors.AsNoTracking()
                join snap in context.EngineSnapshots.AsNoTracking() on actor.SnapshotId equals snap.Id
                where actor.CompanyId == request.CompanyId && actor.ActorId == actorId && actor.SourceId == source.Id
                select (Guid?)snap.SnapshotId).FirstOrDefaultAsync(ct);
            if (nativeSnapshot is not null)
            {
                try
                {
                    var status = await runner.ExecuteAsync(request.Engine, "collection-status", new(request.CompanyId, Guid.NewGuid(),
                        JsonSerializer.SerializeToElement(new { collectionId = actorId, snapshotId = nativeSnapshot })) { Target = target }, ct);
                    if (status.StatusCode == 200 && status.Result.State is "stopped" or "failed") state = proven = status.Result.State;
                }
                // Best effort only: an unreachable agent must still leave the actor recorded as completion_unknown below.
                catch (Exception ex) when (ex is not OperationCanceledException) { }
            }
        }
        await using var lease = await quotaLock.AcquireAsync(request.CompanyId, ct);
        var actors = context.EngineActors.Where(x => x.CompanyId == request.CompanyId && x.Engine == request.Engine &&
            x.ActorId == actorId && (source.Id == Guid.Empty || x.SourceId == source.Id));
        await actors.ExecuteUpdateAsync(s => s.SetProperty(x => x.State, state)
            .SetProperty(x => x.LastSeenAtUtc, (DateTime?)DateTime.UtcNow), ct);
        // Stopping standby does not prove its retained target has been removed.
        if (state == "stopped" || request.Engine is "cassandra" or "mysql" or "mariadb" or "mongodb" && state == "failed")
            await context.EngineArtifactLeases.Where(x => x.CompanyId == request.CompanyId && x.ActorId == actorId &&
                x.Kind == "collector" && x.ReleasedAtUtc == null && actors.Any(a => a.ActorId == x.ActorId))
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.ReleasedAtUtc, (DateTime?)DateTime.UtcNow), ct);
        await lease.CommitAsync(ct);
        return proven;
    }

    public async Task<IReadOnlyList<EngineOperationCapability>> Handle(GetEngineOperationCapabilitiesQuery request, CancellationToken ct)
    {
        _ = await Authorize(request.CompanyId, request.UserId, ct);
        var result = new List<EngineOperationCapability>();
        foreach (var engine in EngineOperationRegistry.Engines)
        {
            var label = engine switch { "mysql" => "MySQL", "mariadb" => "MariaDB", "mongodb" => DunckOps.Application.Common.Helpers.LocalizedText.Select("MongoDB (snapshot lógico mongodump com oplog, não físico)", "MongoDB (logical mongodump snapshot with oplog, not physical)"), _ => "Apache Cassandra (keyspace snapshot + commitlog)" };
            var reason = !runner.Enabled ? "MULTI_ENGINE_OPERATIONS_ENABLED=false"
                : engine == "mongodb" ? "Transactions blocked; source and runtime eligibility checked by agent during execution"
                : "Source and runtime eligibility checked by agent during execution";
            // Ready means an opt-in request is allowed, never proof that local images/storage are eligible.
            var operations = EngineOperationRegistry.Implemented(engine);
            result.Add(new(engine, label, operations, true, runner.Enabled,
                runner.Enabled, reason,
                engine is "mysql" or "mariadb" && bool.TryParse(configuration["PHYSICAL_SNAPSHOTS_ENABLED"], out var snapshots) && snapshots,
                true, engine != "cassandra"));
        }
        return result;
    }

    public async Task<IReadOnlyList<EngineOperationSource>> Handle(GetEngineOperationSourcesQuery request, CancellationToken ct)
    {
        await Authorize(request.CompanyId, request.UserId, ct);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var containers = await docker.ListContainersAsync(false, deadline.Token);
        return containers.Where(c => c.Labels is { } labels &&
                labels.TryGetValue("pitr.managed", out var managed) && managed == "true" &&
                labels.TryGetValue("pitr.company-id", out var company) && company == request.CompanyId.ToString("D"))
            .Select(c => new EngineOperationSource(c.Id, c.Name, c.Image, Detect(c)))
            .Where(c => c.Engine != "postgresql").ToArray();
    }

    private static string Detect(DockerContainerDto container)
    {
        if (container.Labels?.TryGetValue("pitr.engine", out var engine) == true)
            return EngineOperationRegistry.Engines.Contains(engine, StringComparer.Ordinal) ? engine : engine == "postgresql" ? engine : "unknown";
        var image = container.Image.Split('@')[0].Split(':')[0];
        return image switch
        {
            "mysql" or "docker.io/library/mysql" => "mysql",
            "mariadb" or "docker.io/library/mariadb" => "mariadb",
            "mongo" or "docker.io/library/mongo" => "mongodb",
            "cassandra" or "docker.io/library/cassandra" => "cassandra",
            "postgres" or "docker.io/library/postgres" => "postgresql",
            _ => "unknown"
        };
    }
}
