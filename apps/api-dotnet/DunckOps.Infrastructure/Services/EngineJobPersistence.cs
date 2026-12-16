using System.Text.Json;
using System.Text.RegularExpressions;
using System.Net.Sockets;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Infrastructure.Services;

public sealed class EngineJobPersistence(IEngineDbContext context, IEncryptionService encryption,
    IEngineSourceRegistry sources, IEngineCatalogService catalog, IEngineJobQueue queue,
    ICompanyQuotaLock quotaLock, IEngineRegistrationAgent registrationAgent, IPhysicalSnapshotRunner physicalSnapshots,
    IEngineOperationRunner? operationRunner = null, IDockerAgentRunner? dockerAgentRunner = null) : IEngineJobPersistence
{
    private DbContext Database => (DbContext)context;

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

    public async Task<EngineJobView> CreateAsync(EngineJobSubmission request, CancellationToken ct)
    {
        var jobId = request.JobId ?? Guid.NewGuid();
        if (jobId == Guid.Empty) throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Job inválido.", "Invalid job."));
        // The quota lease joins this transaction: no reservation can outlive failed job creation.
        await using var tx = await Database.Database.BeginTransactionAsync(ct);
        await LockCompanyAsync(request.CompanyId, ct);
        var parameters = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(request.Parameters.GetRawText())!;
        var source = await context.EngineSources.AsNoTracking().SingleAsync(x => x.CompanyId == request.CompanyId && x.Id == request.SourceId, ct);
        if (source.State == "deleting")
            throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Origem indisponível para novas operações.", "Source unavailable for new operations."), "engine_source.inactive");
        var host = await context.EngineHosts.AsNoTracking().SingleAsync(x => x.CompanyId == request.CompanyId && x.Id == source.HostId, ct);
        var hostTarget = await ResolveHostTargetAsync(host, ct);
        if (parameters.ContainsKey("sourceContainer"))
            parameters["sourceContainer"] = JsonSerializer.SerializeToElement(source.ContainerId);
        var retained = request.Operation == "configure-standby" ||
            request.Operation is "restore" or "restore-pitr" && parameters.TryGetValue("keepTarget", out var keep) && keep.ValueKind == JsonValueKind.True;
        if (retained && request.Engine == "mongodb")
        {
            var inspected = hostTarget != null
                ? await registrationAgent.InspectAsync(hostTarget, parameters["targetContainer"].GetString()!, request.Engine, "instance", "", ct, purpose: "source")
                : await registrationAgent.InspectAsync(request.CompanyId, parameters["targetContainer"].GetString()!, request.Engine, "instance", "", ct, purpose: "source");
            if (host.AgentId != inspected.AgentId) throw new ForbiddenException("Destino fora do host registrado.");
            parameters["targetContainer"] = JsonSerializer.SerializeToElement(inspected.ContainerId);
        }
        EngineSnapshot? snapshot = null;
        if (parameters.TryGetValue("snapshotId", out var snapshotReference))
        {
            var id = snapshotReference.GetGuid();
            snapshot = await context.EngineSnapshots.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == request.CompanyId &&
                x.SourceId == request.SourceId && x.Engine == request.Engine && (x.Id == id || x.SnapshotId == id) &&
                x.State != "deleting" && x.State != "deleted", ct) ?? throw new ForbiddenException("Snapshot indisponivel.");
            parameters["snapshotId"] = JsonSerializer.SerializeToElement(snapshot.SnapshotId);
        }
        var canonicalHash = ComputeCanonicalParametersHash(parameters);

        var previous = await context.EngineOperationExecutions.AsNoTracking().SingleOrDefaultAsync(x => x.JobExecutionId == jobId, ct);
        if (previous != null)
        {
            if (previous.CompanyId != request.CompanyId || previous.UserId != request.UserId || previous.SourceId != request.SourceId ||
                previous.Engine != request.Engine || previous.Operation != request.Operation || previous.StorageConfigId != request.StorageConfigId ||
                previous.PublishRemote != request.PublishRemote ||
                previous.ServerId != hostTarget?.ServerId || previous.ServerAgentBindingId != hostTarget?.BindingId ||
                previous.AgentInstanceId != hostTarget?.AgentInstanceId || previous.BindingRevision != hostTarget?.ExpectedBindingRevision)
                throw new InvalidOperationException("engine_job.idempotency_conflict");

            if (!string.IsNullOrEmpty(previous.EncryptedParameters))
            {
                var previousParameters = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
                    encryption.Decrypt(previous.EncryptedParameters))!;
                if (!string.Equals(ComputeCanonicalParametersHash(previousParameters), canonicalHash, StringComparison.Ordinal))
                    throw new InvalidOperationException("engine_job.idempotency_conflict");
            }
            else
            {
                var previousJob = await context.JobExecutions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == jobId, ct);
                if (previousJob?.PayloadJson == null) throw new InvalidOperationException("engine_job.idempotency_conflict");
                using var payload = JsonDocument.Parse(previousJob.PayloadJson);
                if (!payload.RootElement.TryGetProperty("parametersHash", out var hash) ||
                    hash.ValueKind != JsonValueKind.String ||
                    !string.Equals(hash.GetString(), canonicalHash, StringComparison.Ordinal))
                    throw new InvalidOperationException("engine_job.idempotency_conflict");
            }

            return View(previous);
        }
        if (snapshot != null && !await context.EngineSnapshots.AsNoTracking().AnyAsync(x => x.Id == snapshot.Id &&
                x.CompanyId == request.CompanyId && x.State != "deleting" && x.State != "deleted", ct))
            throw new InvalidOperationException("engine_catalog.snapshot_deleting");
        var job = new JobExecution
        {
            Id = jobId, CompanyId = request.CompanyId, ProjectId = source.ProjectId, Type = "engine_operation",
            Status = JobStatus.Pending, QueueName = ResolveQueue(request.Operation), MaxRetries = 0,
            PayloadJson = JsonSerializer.Serialize(new { sourceId = source.Id, operationId = jobId, engine = request.Engine, operation = request.Operation,
                parametersHash = canonicalHash })
        };
        var execution = new EngineOperationExecution
        {
            CompanyId = request.CompanyId, ProjectId = source.ProjectId, SourceId = source.Id, UserId = request.UserId,
            JobExecutionId = jobId, OperationId = jobId, Engine = request.Engine, Operation = request.Operation,
            ServerId = hostTarget?.ServerId, ServerAgentBindingId = hostTarget?.BindingId,
            AgentInstanceId = hostTarget?.AgentInstanceId, BindingRevision = hostTarget?.ExpectedBindingRevision,
            StorageConfigId = request.StorageConfigId, PublishRemote = request.PublishRemote,
            EncryptedParameters = encryption.Encrypt(JsonSerializer.Serialize(parameters)),
            CredentialsExpireAtUtc = DateTime.UtcNow.AddHours(24), SnapshotId = snapshot?.Id,
            State = "reserving"
        };
        context.JobExecutions.Add(job);
        context.EngineOperationExecutions.Add(execution);
        if (snapshot != null) context.EngineArtifactLeases.Add(new EngineArtifactLease
        { CompanyId = request.CompanyId, SnapshotCatalogId = snapshot.Id, ExecutionId = execution.Id, Kind = "native_execution" });
        await context.SaveChangesAsync(ct);
        if (retained)
        {
            var target = parameters.TryGetValue("targetContainer", out var container) ? container.GetString()! : $"engine-job-{jobId:N}";
            execution.TargetReservationSourceId = (await sources.ReserveAsync(request.CompanyId, source.Id, target,
                "", ct, execution.Id)).Id;
        }
        execution.State = "queued";
        await context.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return View(execution);
    }

    public async Task<EngineJobView?> GetAsync(Guid companyId, Guid jobId, CancellationToken ct)
    {
        var execution = await context.EngineOperationExecutions.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.JobExecutionId == jobId, ct);
        return execution == null ? null : View(execution);
    }

    public async Task<IReadOnlyList<EngineJobView>> ListAsync(Guid companyId, int limit, CancellationToken ct) =>
        (await context.EngineOperationExecutions.AsNoTracking().Where(x => x.CompanyId == companyId)
            .OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id).Take(Math.Clamp(limit, 1, 100)).ToListAsync(ct)).Select(View).ToArray();

    public async Task<bool> CancelQueuedAsync(Guid companyId, Guid jobId, CancellationToken ct)
    {
        await using var tx = await Database.Database.BeginTransactionAsync(ct);
        await LockCompanyAsync(companyId, ct);
        var execution = await context.EngineOperationExecutions.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.JobExecutionId == jobId, ct);
        if (execution == null) return false;
        if (await context.EngineOperationExecutions.Where(x => x.Id == execution.Id && x.State == "queued" && x.NativeDispatchedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "cancelled").SetProperty(x => x.EncryptedParameters, (string?)null)
                .SetProperty(x => x.ClaimId, (Guid?)null).SetProperty(x => x.ClaimExpiresAtUtc, (DateTime?)null), ct) == 0) return false;
        await ReleaseNoEffectsAsync(execution, ct);
        await SetJobAsync(jobId, JobStatus.Cancelled, null, ct);
        await tx.CommitAsync(ct);
        return true;
    }

    public Task<bool> RequestPublicationAsync(Guid companyId, Guid jobId, CancellationToken ct) =>
        context.EngineOperationExecutions.AsNoTracking().AnyAsync(x => x.CompanyId == companyId && x.JobExecutionId == jobId &&
            x.State == "native_completed" && x.NativeCompletedAtUtc != null && x.ClaimId == null, ct);

    public async Task<EngineJobClaim?> ClaimNativeAsync(Guid jobId, CancellationToken ct)
    {
        var claimId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        await using var tx = await Database.Database.BeginTransactionAsync(ct);
        if (await context.EngineOperationExecutions.Where(x => x.JobExecutionId == jobId && x.State == "queued" && x.ClaimId == null && x.NativeDispatchedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "executing").SetProperty(x => x.ClaimId, (Guid?)claimId)
                .SetProperty(x => x.ClaimExpiresAtUtc, (DateTime?)now.AddHours(4)), ct) == 0) return null;
        var execution = await context.EngineOperationExecutions.AsNoTracking().SingleAsync(x => x.JobExecutionId == jobId && x.ClaimId == claimId, ct);
        await context.JobExecutions.Where(x => x.Id == jobId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, JobStatus.Running)
            .SetProperty(x => x.StartedAt, (DateTime?)now), ct);
        await tx.CommitAsync(ct);
        return new(jobId, execution.OperationId, execution.CompanyId, execution.UserId, execution.SourceId,
            execution.Engine, execution.Operation, claimId, execution.CredentialsExpireAtUtc ?? now,
            execution.EncryptedParameters ?? "", execution.StorageConfigId, execution.PublishRemote)
        {
            ServerId = execution.ServerId,
            ServerAgentBindingId = execution.ServerAgentBindingId,
            AgentInstanceId = execution.AgentInstanceId,
            BindingRevision = execution.BindingRevision
        };
    }

    public async Task<bool> MarkNativeDispatchedAsync(EngineJobClaim claim, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        await using var tx = await Database.Database.BeginTransactionAsync(ct);
        await LockCompanyAsync(claim.CompanyId, ct);
        if (claim.ServerAgentBindingId is { } bindingId)
        {
            if (claim.ServerId is not { } serverId || claim.AgentInstanceId is not { } agentInstanceId || claim.BindingRevision is not { } revision)
                throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Vínculo do agente da execução incompleto.", "Run agent binding incomplete."), "server_agent.binding_mismatch");
            if (!await context.ServerAgentBindings.AsNoTracking().AnyAsync(b =>
                    b.CompanyId == claim.CompanyId && b.Id == bindingId && b.ServerId == serverId &&
                    b.AgentInstanceId == agentInstanceId && b.Revision == revision && b.IsActive && b.State == "active", ct))
                throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Vínculo do agente remoto inativo ou alterado antes do despacho.", "Remote agent binding inactive or changed before dispatch."), "server_agent.binding_not_active");
        }
        var dispatched = await context.EngineOperationExecutions.Where(x => x.JobExecutionId == claim.JobId && x.ClaimId == claim.ClaimId &&
            x.State == "executing" && x.NativeDispatchedAtUtc == null && x.ClaimExpiresAtUtc > now && x.CredentialsExpireAtUtc > now &&
            x.ServerId == claim.ServerId && x.ServerAgentBindingId == claim.ServerAgentBindingId &&
            x.AgentInstanceId == claim.AgentInstanceId && x.BindingRevision == claim.BindingRevision)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.NativeDispatchedAtUtc, (DateTime?)now), ct) == 1;
        await tx.CommitAsync(ct);
        return dispatched;
    }

    public async Task SaveNativeCompletionAsync(EngineJobClaim claim, EngineOperationResponse response, PhysicalSnapshotResult? physical, CancellationToken ct)
    {
        await using var tx = await Database.Database.BeginTransactionAsync(ct);
        await LockCompanyAsync(claim.CompanyId, ct);
        var execution = await context.EngineOperationExecutions.AsNoTracking().SingleAsync(x => x.JobExecutionId == claim.JobId, ct);
        // Only IDs, hashes and verified control evidence survive; no native dataset payload/path.
        var proof = new Dictionary<string, object?> { ["state"] = response.Result.State };
        if (response.Result.Details.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("engine_job.native_proof_invalid");
        foreach (var field in new[] { "snapshotId", "collectionId", "actorId", "manifestSha256", "snapshotManifestSha256", "targetContainerId", "credentialsRemoved", "completionUnknown", "targetRetained", "restoreValidated" })
        {
            if (!response.Result.Details.TryGetProperty(field, out var value) || value.ValueKind == JsonValueKind.Null) continue;
            var valid = field switch
            {
                "snapshotId" or "collectionId" or "actorId" => value.ValueKind == JsonValueKind.String && value.TryGetGuid(out var id) && id != Guid.Empty,
                "manifestSha256" or "snapshotManifestSha256" or "targetContainerId" => value.ValueKind == JsonValueKind.String &&
                    value.GetString() is { Length: 64 } hash && hash.All(c => c is >= 'a' and <= 'f' or >= '0' and <= '9'),
                _ => value.ValueKind is JsonValueKind.True or JsonValueKind.False
            };
            if (!valid) throw new InvalidDataException("engine_job.native_proof_invalid");
            proof[field] = value.Clone();
        }
        if (claim.Operation == "verify-restore")
        {
            foreach (var field in new[] { "baseDataset", "restoredDataset" })
                if (response.Result.Details.TryGetProperty(field, out var dataset) && dataset.TryGetProperty("sha256", out var digest) &&
                    digest.GetString() is { Length: 64 } hash && hash.All(char.IsAsciiHexDigit))
                    proof[field] = hash;
            if (response.Result.Details.TryGetProperty("validation", out var validation) &&
                validation.TryGetProperty("dataIntegrityCertified", out var integrity))
                proof["dataIntegrityCertified"] = integrity.GetBoolean();
        }
        if (claim.Engine == "cassandra" && response.Result.Details.TryGetProperty("code", out var cassandraCode) &&
            cassandraCode.ValueKind == JsonValueKind.String && DunckOps.Application.Common.Helpers.CassandraOperationErrors.Known(cassandraCode.GetString()))
            proof["code"] = cassandraCode.GetString();
        if (execution.TargetReservationSourceId != null && !proof.ContainsKey("targetContainerId"))
        {
            using var parameters = JsonDocument.Parse(encryption.Decrypt(execution.EncryptedParameters!));
            if (parameters.RootElement.TryGetProperty("targetContainer", out var target) && target.ValueKind == JsonValueKind.String &&
                target.GetString() is { Length: 64 } identity && identity.All(c => c is >= 'a' and <= 'f' or >= '0' and <= '9'))
                proof["targetContainerId"] = target.Clone();
        }
        if (physical != null) { proof["snapshotId"] = physical.SnapshotId; proof["manifestSha256"] = physical.ManifestSha256; }
        var now = DateTime.UtcNow;
        if (await context.EngineOperationExecutions.Where(x => x.Id == execution.Id && x.ClaimId == claim.ClaimId && x.State == "executing" && x.NativeDispatchedAtUtc != null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "native_completed").SetProperty(x => x.NativeCompletedAtUtc, (DateTime?)now)
                .SetProperty(x => x.ResultJson, JsonSerializer.Serialize(proof))
                .SetProperty(x => x.EncryptedParameters, execution.TargetReservationSourceId != null && !proof.ContainsKey("targetContainerId") ? execution.EncryptedParameters : null)
                .SetProperty(x => x.ClaimId, (Guid?)null).SetProperty(x => x.ClaimExpiresAtUtc, (DateTime?)null), ct) != 1)
            throw new InvalidOperationException("engine_job.claim_lost");
        await RecordActorAsync(execution, claim, response.Result, ct);
        await DunckOps.Application.Services.EngineRestoreValidationRecorder.RecordAsync(context,
            claim.CompanyId, claim.SourceId, claim.Engine, claim.Operation, response, ct);
        await tx.CommitAsync(ct);
    }

    public async Task SaveRecoveryCompletionAsync(EngineJobClaim claim, CancellationToken ct)
    {
        if (claim.Operation != "recover-local") throw new InvalidOperationException("engine_job.invalid_recovery_completion");
        if (await context.EngineOperationExecutions.Where(x => x.JobExecutionId == claim.JobId && x.ClaimId == claim.ClaimId &&
                x.State == "executing" && x.NativeDispatchedAtUtc == null && x.SnapshotId != null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "native_completed").SetProperty(x => x.NativeCompletedAtUtc, (DateTime?)DateTime.UtcNow)
                .SetProperty(x => x.EncryptedParameters, (string?)null).SetProperty(x => x.ClaimId, (Guid?)null)
                .SetProperty(x => x.ClaimExpiresAtUtc, (DateTime?)null), ct) != 1)
            throw new InvalidOperationException("engine_job.recovery_claim_lost");
    }

    public async Task FinishNativeAsync(EngineJobClaim claim, bool unknown, string errorCode, CancellationToken ct, Guid? failedCollectorId = null)
    {
        await using var tx = await Database.Database.BeginTransactionAsync(ct);
        await LockCompanyAsync(claim.CompanyId, ct);
        var execution = await context.EngineOperationExecutions.AsNoTracking().SingleAsync(x => x.JobExecutionId == claim.JobId, ct);
        // Only a recognized snapshot/admission refusal proves cleanup/no retained effects after dispatch.
        // A binlog collector that had already failed is removed by stop: proven terminal, no retained effects.
        var failedCollector = !unknown && failedCollectorId.HasValue && execution.Engine is "mysql" or "mariadb" or "mongodb" &&
            execution.Operation == "stop-log-collection" && errorCode == "collector_failed_stopped";
        // The MySQL/MariaDB/MongoDB modules reject a busy agent before any effect (single in-process gate).
        var busy = !unknown && errorCode == "engine_operation.busy" && execution.Engine is "mysql" or "mariadb" or "mongodb";
        var definitiveRefusal = failedCollector || busy || !unknown && execution.Engine == "cassandra" &&
            DunckOps.Application.Common.Helpers.CassandraOperationErrors.DefinitiveRefusal(execution.Operation, errorCode);
        unknown |= execution.NativeDispatchedAtUtc != null && !definitiveRefusal;
        if (await context.EngineOperationExecutions.Where(x => x.Id == execution.Id && x.ClaimId == claim.ClaimId && (x.State == "executing" || x.State == "recovering"))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, unknown ? "completion_unknown" : "failed")
                .SetProperty(x => x.ErrorCode, errorCode).SetProperty(x => x.EncryptedParameters, (string?)null)
                .SetProperty(x => x.ClaimId, (Guid?)null).SetProperty(x => x.ClaimExpiresAtUtc, (DateTime?)null), ct) == 0) return;
        if (!unknown) await ReleaseNoEffectsAsync(execution, ct);
        if (failedCollector)
        {
            await context.EngineArtifactLeases.Where(l => l.CompanyId == execution.CompanyId && l.ActorId == failedCollectorId && l.ReleasedAtUtc == null)
                .ExecuteUpdateAsync(x => x.SetProperty(l => l.ReleasedAtUtc, (DateTime?)DateTime.UtcNow), ct);
            await context.EngineActors.Where(a => a.CompanyId == execution.CompanyId && a.SourceId == execution.SourceId && a.ActorId == failedCollectorId &&
                    a.Kind == "collector" && a.State != "stopped" && a.State != "removed")
                .ExecuteUpdateAsync(x => x.SetProperty(a => a.State, "failed").SetProperty(a => a.LastSeenAtUtc, DateTime.UtcNow), ct);
        }
        await SetJobAsync(claim.JobId, JobStatus.Failed, errorCode, ct);
        await tx.CommitAsync(ct);
        if (unknown && execution.TargetReservationSourceId is { } reservation) await sources.ReconcileAsync(claim.CompanyId, reservation, ct);
    }

    public async Task PublishNativeCompletionAsync(Guid jobId, CancellationToken ct)
    {
        var claimId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        if (await context.EngineOperationExecutions.Where(x => x.JobExecutionId == jobId && x.State == "native_completed" && x.ClaimId == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "publishing").SetProperty(x => x.ClaimId, (Guid?)claimId)
                .SetProperty(x => x.ClaimExpiresAtUtc, (DateTime?)now.AddHours(13)), ct) == 0) return;
        var execution = await context.EngineOperationExecutions.AsNoTracking().SingleAsync(x => x.JobExecutionId == jobId, ct);
        try
        {
            if (execution.TargetReservationSourceId is { } reservation)
            {
                using var proof = JsonDocument.Parse(execution.ResultJson ?? "{}");
                if (!proof.RootElement.TryGetProperty("targetContainerId", out var target) ||
                    target.ValueKind != JsonValueKind.String || target.GetString() is not { Length: 64 } container ||
                    !container.All(c => c is >= 'a' and <= 'f' or >= '0' and <= '9'))
                    throw new InvalidOperationException("engine_job.target_identity_unverified");
                // Idempotent source inspection/finalization precedes public completion, never native replay.
                await sources.FinalizeAsync(execution.CompanyId, reservation, container, ct);
            }
            using var completion = JsonDocument.Parse(execution.ResultJson ?? "{}");
            var waitingForSchema = execution.Engine == "cassandra" && execution.Operation == "snapshot" &&
                completion.RootElement.GetProperty("state").GetString() == "waiting-for-schema";
            if (!waitingForSchema && execution.Operation is "physical-snapshot" or "snapshot")
                await catalog.CaptureAsync(execution.Id, ct);
            if (execution.PublishRemote && !waitingForSchema) await catalog.PublishAsync(execution.Id, ct);
            await using var tx = await Database.Database.BeginTransactionAsync(ct);
            await LockCompanyAsync(execution.CompanyId, ct);
            if (await context.EngineOperationExecutions.Where(x => x.Id == execution.Id && x.State == "publishing" && x.ClaimId == claimId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "completed").SetProperty(x => x.ErrorCode, (string?)null)
                    .SetProperty(x => x.ClaimId, (Guid?)null).SetProperty(x => x.ClaimExpiresAtUtc, (DateTime?)null), ct) != 1)
                throw new InvalidOperationException("engine_job.publication_claim_lost");
            await context.EngineArtifactLeases.Where(x => x.ExecutionId == execution.Id && x.Kind != "retained_target" && x.ReleasedAtUtc == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.ReleasedAtUtc, (DateTime?)DateTime.UtcNow), ct);
            await SetJobAsync(jobId, JobStatus.Completed, null, ct);
            await tx.CommitAsync(ct);
        }
        catch (Exception exception)
        {
            var errorCode = PublicationFailureCode(exception);
            await context.EngineOperationExecutions.Where(x => x.Id == execution.Id && x.State == "publishing" && x.ClaimId == claimId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "native_completed").SetProperty(x => x.ErrorCode, errorCode)
                    .SetProperty(x => x.ClaimId, (Guid?)null).SetProperty(x => x.ClaimExpiresAtUtc, (DateTime?)null), CancellationToken.None);
            await SetJobAsync(jobId, JobStatus.Failed, errorCode, CancellationToken.None);
            throw new InvalidOperationException(errorCode, exception); // inner kept for worker logs only
        }
    }

    private static string PublicationFailureCode(Exception exception) => exception switch
    {
        InvalidOperationException invalid when invalid.Message.StartsWith("engine_catalog.", StringComparison.Ordinal) => invalid.Message,
        EngineArtifactStorageException storage => $"engine_job.artifact_storage_http_{(int)storage.StatusCode}",
        HttpRequestException { StatusCode: { } status } => $"engine_job.artifact_http_{(int)status}",
        HttpRequestException { InnerException: SocketException socket } =>
            $"engine_job.artifact_socket_{socket.SocketErrorCode.ToString().ToLowerInvariant()}",
        HttpRequestException => "engine_job.artifact_transport_network",
        InvalidDataException => "engine_job.artifact_invalid_data",
        OperationCanceledException => "engine_job.publication_cancelled",
        _ => "engine_job.publication_" + Regex.Replace(exception.GetType().Name,
            "[^A-Za-z0-9]+", "_").Trim('_').ToLowerInvariant()
    };

    public async Task ReconcileExpiredClaimsAsync(CancellationToken ct)
    {
        await ReconcileDefinitiveCassandraRefusalsAsync(ct);
        await ReconcileAbsentPhysicalSnapshotsAsync(ct);
        await ReconcileAbsentMongoSnapshotsAsync(null, null, ct);
        await ReconcileNativePublishedEndpointsAsync(ct);
        var now = DateTime.UtcNow;
        var expired = await context.EngineOperationExecutions.AsNoTracking().Where(x => x.ClaimExpiresAtUtc < now && x.ClaimId != null)
            .OrderBy(x => x.ClaimExpiresAtUtc).Take(100).ToListAsync(ct);
        foreach (var execution in expired)
        {
            if (execution.State == "publishing")
            {
                await context.EngineOperationExecutions.Where(x => x.Id == execution.Id && x.State == "publishing" && x.ClaimId == execution.ClaimId && x.ClaimExpiresAtUtc < now)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "native_completed").SetProperty(x => x.ClaimId, (Guid?)null)
                        .SetProperty(x => x.ClaimExpiresAtUtc, (DateTime?)null), ct);
            }
            else if (execution.State is "executing" or "recovering")
            {
                await FinishNativeAsync(new(execution.JobExecutionId, execution.OperationId, execution.CompanyId, execution.UserId, execution.SourceId,
                    execution.Engine, execution.Operation, execution.ClaimId!.Value, now, "", execution.StorageConfigId, execution.PublishRemote)
                {
                    ServerId = execution.ServerId,
                    ServerAgentBindingId = execution.ServerAgentBindingId,
                    AgentInstanceId = execution.AgentInstanceId,
                    BindingRevision = execution.BindingRevision
                },
                    execution.NativeDispatchedAtUtc != null, "engine_job.worker_claim_expired", ct);
            }
        }
        var completed = await context.EngineOperationExecutions.AsNoTracking()
            .Where(x => x.State == "native_completed" && x.NativeCompletedAtUtc != null && x.ClaimId == null)
            .OrderBy(x => x.NativeCompletedAtUtc).Take(100).Select(x => new { x.JobExecutionId, x.Operation }).ToListAsync(ct);
        foreach (var execution in completed) queue.Enqueue(execution.JobExecutionId, ResolveQueue(execution.Operation));
        await DispatchQueuedAsync(ct);
    }

    public async Task<int> FailInterruptedVerificationsAsync(DateTime workerStartedAtUtc, CancellationToken ct)
    {
        // The worker calls the agent synchronously, so a verification dispatched before this worker started has no live
        // owner (single Hangfire worker per installation). It restores into an isolated throwaway node: the source,
        // the catalog and target reservations are untouched, so failing it releases only its own read leases.
        var interrupted = await context.EngineOperationExecutions.AsNoTracking().Where(x => x.Operation == "verify-restore" &&
                (x.Engine == "mysql" || x.Engine == "mariadb" || x.Engine == "mongodb" || x.Engine == "cassandra") &&
                (x.State == "executing" || x.State == "recovering") && x.ClaimId != null && x.TargetReservationSourceId == null &&
                x.NativeDispatchedAtUtc != null && x.NativeDispatchedAtUtc < workerStartedAtUtc)
            .Take(100).ToListAsync(ct);
        const string code = "engine_job.interrupted_by_restart";
        var settled = 0;
        foreach (var execution in interrupted)
        {
            await using var tx = await Database.Database.BeginTransactionAsync(ct);
            await LockCompanyAsync(execution.CompanyId, ct);
            if (await context.EngineOperationExecutions.Where(x => x.Id == execution.Id && x.ClaimId == execution.ClaimId &&
                        (x.State == "executing" || x.State == "recovering"))
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "failed").SetProperty(x => x.ErrorCode, code)
                        .SetProperty(x => x.EncryptedParameters, (string?)null).SetProperty(x => x.ClaimId, (Guid?)null)
                        .SetProperty(x => x.ClaimExpiresAtUtc, (DateTime?)null), ct) == 1)
            {
                await ReleaseNoEffectsAsync(execution, ct);
                await SetJobAsync(execution.JobExecutionId, JobStatus.Failed, code, ct);
                settled++;
            }
            await tx.CommitAsync(ct);
        }
        return settled;
    }

    public async Task DispatchQueuedAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var jobs = await context.EngineOperationExecutions.AsNoTracking().Where(x => x.State == "queued" && x.NativeDispatchedAtUtc == null &&
            (x.ClaimExpiresAtUtc == null || x.ClaimExpiresAtUtc < now)).OrderBy(x => x.CreatedAt).Take(100).ToListAsync(ct);
        foreach (var execution in jobs)
        {
            if (await context.EngineOperationExecutions.Where(x => x.Id == execution.Id && x.State == "queued" &&
                    (x.ClaimExpiresAtUtc == null || x.ClaimExpiresAtUtc < now))
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.ClaimExpiresAtUtc, (DateTime?)now.AddMinutes(5)), ct) == 0) continue;
            try
            {
                var hangfire = queue.Enqueue(execution.JobExecutionId, ResolveQueue(execution.Operation));
                await context.EngineOperationExecutions.Where(x => x.Id == execution.Id && x.State == "queued")
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.HangfireId, hangfire), ct);
            }
            catch { /* Durable queued row remains eligible after dispatch backoff. */ }
        }
    }

    public async Task ReconcileAbsentMySqlTargetAsync(Guid companyId, Guid targetSourceId, string engine, CancellationToken ct)
    {
        if (engine is not ("mysql" or "mariadb")) throw new ArgumentException("Unsupported target engine.");
        var label = engine == "mysql" ? "MySQL" : "MariaDB";
        ConflictException Pending() => new(DunckOps.Application.Common.Helpers.LocalizedText.Select(
            $"A reconciliação do alvo {label} exige identidade confirmada e nenhuma execução pendente ou incerta.",
            $"Reconciliation of the {label} target requires verified identity and no pending or uncertain execution."), $"{engine}.target_reconciliation_pending");
        await using var tx = await Database.Database.BeginTransactionAsync(ct);
        await LockCompanyAsync(companyId, ct);
        await using var quota = await quotaLock.AcquireAsync(companyId, ct);
        var target = await context.EngineSources.SingleOrDefaultAsync(s => s.CompanyId == companyId && s.Id == targetSourceId &&
            s.Engine == engine && s.IsRestoreTarget, ct) ?? throw new ForbiddenException();
        if (target.State == "released" && !target.IsActive) return;
        var origin = await context.EngineSources.AsNoTracking().SingleOrDefaultAsync(s => s.CompanyId == companyId &&
            s.Id == target.OriginSourceId && s.Engine == engine && !s.IsRestoreTarget && s.HostId == target.HostId && s.ProjectId == target.ProjectId, ct)
            ?? throw new ForbiddenException();
        if (target.State != "active" || !target.IsActive || target.ContainerId == origin.ContainerId ||
            !Regex.IsMatch(target.ContainerId, "\\A[a-f0-9]{64}\\z") ||
            await context.EngineOperationExecutions.AsNoTracking().AnyAsync(e => e.CompanyId == companyId &&
                (e.SourceId == target.Id || e.SourceId == origin.Id || e.TargetReservationSourceId == target.Id) &&
                e.State != "completed" && e.State != "failed" && e.State != "cancelled", ct) ||
            await context.EngineActors.AsNoTracking().AnyAsync(a => a.CompanyId == companyId && a.SourceId == target.Id &&
                a.State != "stopped" && a.State != "removed", ct)) throw Pending();
        var executions = await context.EngineOperationExecutions.AsNoTracking().Where(e => e.CompanyId == companyId &&
            e.Engine == engine && e.SourceId == origin.Id && e.TargetReservationSourceId == target.Id)
            .OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id).ToListAsync(ct);
        // Synchronous legacy restores have no execution row. Their active state
        // and full ID can only come from FinalizeAsync's verified target inspection.
        // A pending:<uuid> placeholder or reconciliation_required state is not proof.
        var owner = executions.FirstOrDefault();
        if (owner != null && (owner.State != "completed" || owner.NativeCompletedAtUtc == null ||
                owner.Operation is not ("restore" or "restore-pitr")) ||
            target.ReservationOwnerExecutionId != null && target.ReservationOwnerExecutionId != owner?.Id) throw Pending();
        var completed = executions.Where(e => e.State == "completed").ToArray();
        var ids = completed.Select(e => e.Id).ToArray();
        var actors = completed.Select(e =>
        {
            using var proof = JsonDocument.Parse(e.ResultJson ?? "{}");
            if (!proof.RootElement.TryGetProperty("targetContainerId", out var identity) || identity.GetString() != target.ContainerId) throw Pending();
            return proof.RootElement.TryGetProperty("actorId", out var actor) ? actor.GetGuid() : e.OperationId;
        }).ToArray();
        if (actors.Length > 0 && await context.EngineActors.AsNoTracking().CountAsync(a => a.CompanyId == companyId &&
            a.Engine == engine && a.SourceId == origin.Id && a.Kind == "retained_target" && actors.Contains(a.ActorId) &&
            (a.State == "validated" || a.State == "stopped" || a.State == "removed"), ct) != actors.Distinct().Count()) throw Pending();
        var otherProofs = await context.EngineOperationExecutions.AsNoTracking().Where(e => e.CompanyId == companyId &&
            e.Engine == engine && e.TargetReservationSourceId != null && e.TargetReservationSourceId != target.Id && e.ResultJson != null)
            .Select(e => new { e.OperationId, e.ResultJson }).ToListAsync(ct);
        foreach (var other in otherProofs)
        {
            using var proof = JsonDocument.Parse(other.ResultJson!);
            var actorId = proof.RootElement.TryGetProperty("actorId", out var actor) ? actor.GetGuid() : other.OperationId;
            if (actors.Contains(actorId)) throw Pending();
        }
        var host = await context.EngineHosts.AsNoTracking().SingleAsync(h => h.CompanyId == companyId && h.Id == target.HostId, ct);
        var hostTarget = await ResolveHostTargetAsync(host, ct);
        var presence = hostTarget != null
            ? await registrationAgent.GetContainerPresenceAsync(hostTarget, target.ContainerId, ct)
            : await registrationAgent.GetContainerPresenceAsync(companyId, target.ContainerId, ct);
        if (presence.CompanyId != companyId || presence.ContainerId != target.ContainerId || presence.AgentId != host.AgentId)
            throw new ConflictException(DunckOps.Application.Common.Helpers.LocalizedText.Select(
                $"Não foi possível confirmar a ausência do alvo {label} no host registrado.",
                $"The {label} target's absence could not be confirmed on its registered host."), $"{engine}.target_host_unverified");
        if (presence.Present)
            throw new ConflictException(DunckOps.Application.Common.Helpers.LocalizedText.Select(
                $"O container do alvo {label} ainda existe. Remova o alvo externo antes de reconciliar seu cadastro.",
                $"The {label} target container still exists. Remove the external target before reconciling its registration."), $"{engine}.target_still_present");
        await context.EngineArtifactLeases.Where(l => l.CompanyId == companyId && l.Kind == "native_execution" &&
            l.ExecutionId != null && ids.Contains(l.ExecutionId.Value) && l.ReleasedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.ReleasedAtUtc, (DateTime?)DateTime.UtcNow), ct);
        await context.EngineActors.Where(a => a.CompanyId == companyId && a.Engine == engine && a.SourceId == origin.Id &&
            a.Kind == "retained_target" && actors.Contains(a.ActorId))
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.State, "removed").SetProperty(a => a.LastSeenAtUtc, (DateTime?)DateTime.UtcNow), ct);
        await context.EngineArtifactLeases.Where(l => l.CompanyId == companyId && l.Kind == "retained_target" &&
            l.ActorId != null && actors.Contains(l.ActorId.Value) && l.ReleasedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.ReleasedAtUtc, (DateTime?)DateTime.UtcNow), ct);
        target.State = "released";
        target.CredentialSecretId = null;
        target.Deactivate();
        await context.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task ReserveOperationLeaseAsync(Guid companyId, Guid sourceId, Guid operationId, string engine, Guid nativeSnapshot, CancellationToken ct)
    {
        await using var tx = await Database.Database.BeginTransactionAsync(ct);
        await LockCompanyAsync(companyId, ct);
        if (!await context.EngineSources.AsNoTracking().AnyAsync(s => s.CompanyId == companyId && s.Id == sourceId && s.State != "deleting", ct))
            throw new ForbiddenException();
        var snapshot = await context.EngineSnapshots.AsNoTracking().SingleAsync(s => s.CompanyId == companyId && s.SourceId == sourceId &&
            s.Engine == engine && (s.Id == nativeSnapshot || s.SnapshotId == nativeSnapshot) && s.State != "deleted" && s.State != "deleting", ct);
        context.EngineActors.Add(new EngineActor { CompanyId = companyId, SourceId = sourceId, ActorId = operationId,
            Engine = engine, Kind = "native_execution", SnapshotId = snapshot.Id, State = "pending", LastSeenAtUtc = DateTime.UtcNow });
        context.EngineArtifactLeases.Add(new EngineArtifactLease { CompanyId = companyId, SnapshotCatalogId = snapshot.Id,
            ActorId = operationId, Kind = "native_execution" });
        await context.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task ReleaseOperationLeaseAsync(Guid companyId, Guid operationId, CancellationToken ct)
    {
        await using var tx = await Database.Database.BeginTransactionAsync(ct);
        await LockCompanyAsync(companyId, ct);
        await context.EngineArtifactLeases.Where(l => l.CompanyId == companyId && l.ActorId == operationId &&
            l.Kind == "native_execution" && l.ReleasedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.ReleasedAtUtc, (DateTime?)DateTime.UtcNow), ct);
        await context.EngineActors.Where(a => a.CompanyId == companyId && a.ActorId == operationId && a.Kind == "native_execution")
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.State, "stopped").SetProperty(a => a.LastSeenAtUtc, (DateTime?)DateTime.UtcNow), ct);
        await tx.CommitAsync(ct);
    }

    public async Task ReserveCollectorAsync(Guid companyId, Guid sourceId, Guid id, string engine, Guid nativeSnapshot, CancellationToken ct)
    {
        await using var tx = await Database.Database.BeginTransactionAsync(ct);
        await LockCompanyAsync(companyId, ct);
        await using var lease = await quotaLock.AcquireAsync(companyId, ct);
        if (!await context.EngineSources.AsNoTracking().AnyAsync(s => s.Id == sourceId && s.CompanyId == companyId &&
            s.IsActive && s.State == "active", ct))
            throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select(
                "Origem indisponível para novas operações.", "Source unavailable for new operations."), "engine_source.inactive");
        var snapshot = await context.EngineSnapshots.AsNoTracking().SingleAsync(s => s.CompanyId == companyId &&
            s.SourceId == sourceId && s.Engine == engine && (s.Id == nativeSnapshot || s.SnapshotId == nativeSnapshot) &&
            s.State != "deleted" && s.State != "deleting", ct);
        context.EngineActors.Add(new EngineActor { CompanyId = companyId, SourceId = sourceId, ActorId = id,
            Engine = engine, Kind = "collector", SnapshotId = snapshot.Id, State = "pending", LastSeenAtUtc = DateTime.UtcNow });
        context.EngineArtifactLeases.Add(new EngineArtifactLease { CompanyId = companyId, SnapshotCatalogId = snapshot.Id,
            ActorId = id, Kind = "collector" });
        await context.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task ConfirmCollectorAsync(Guid companyId, Guid sourceId, Guid id, string engine,
        EngineOperationResponse? response, CancellationToken ct)
    {
        var proven = response is { StatusCode: >= 200 and < 300 } && response.Result.OperationId == id &&
            response.Result.Engine == engine && response.Result.Operation == "start-log-collection" &&
            response.Result.State is "running" or "collecting" && response.Result.Details.ValueKind == JsonValueKind.Object &&
            !(response.Result.Details.TryGetProperty("completionUnknown", out var unknown) && unknown.ValueKind == JsonValueKind.True) &&
            response.Result.Details.TryGetProperty("collectionId", out var reference) && reference.TryGetGuid(out var collectionId) && collectionId == id;
        // A Cassandra admission refusal (e.g. collector already running) happens before any collector exists: definitive.
        var refused = !proven && engine == "cassandra" && response is { StatusCode: 422 } && response.Result.State == "rejected" &&
            response.Result.Details.ValueKind == JsonValueKind.Object && response.Result.Details.TryGetProperty("code", out var code) &&
            code.ValueKind == JsonValueKind.String && DunckOps.Application.Common.Helpers.CassandraOperationErrors.AdmissionRefusal(code.GetString());
        var state = proven ? response!.Result.State : refused ? "failed" : "completion_unknown";
        await using var tx = await Database.Database.BeginTransactionAsync(ct);
        await LockCompanyAsync(companyId, ct);
        await using var lease = await quotaLock.AcquireAsync(companyId, ct);
        var actor = await context.EngineActors.SingleAsync(a => a.CompanyId == companyId && a.SourceId == sourceId && a.ActorId == id, ct);
        if (refused)
            await context.EngineArtifactLeases.Where(l => l.CompanyId == companyId && l.ActorId == id && l.ReleasedAtUtc == null)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.ReleasedAtUtc, (DateTime?)DateTime.UtcNow), ct);
        actor.State = state;
        actor.LastSeenAtUtc = DateTime.UtcNow;
        if (proven && response!.Result.Details.TryGetProperty("collectorContainerId", out var container) && container.ValueKind == JsonValueKind.String &&
            System.Text.RegularExpressions.Regex.IsMatch(container.GetString()!, @"\A[a-f0-9]{64}\z")) actor.ContainerId = container.GetString();
        actor.MarkAsUpdated();
        await context.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private async Task RecordActorAsync(EngineOperationExecution execution, EngineJobClaim claim, EngineOperationResult result, CancellationToken ct)
    {
        using var document = JsonDocument.Parse(encryption.Decrypt(execution.EncryptedParameters!));
        var p = document.RootElement;
        if (EngineOperationRegistry.IsActorControl(claim.Engine, claim.Operation, p))
        {
            var actorId = p.GetProperty("collectionId").GetGuid();
            var completionUnknown = result.Details.TryGetProperty("completionUnknown", out var unknown) && unknown.ValueKind == JsonValueKind.True;
            var proven = (result.State == "stopped" || claim.Engine == "cassandra" && result.State == "failed") && !completionUnknown;
            await context.EngineActors.Where(x => x.CompanyId == claim.CompanyId && x.Engine == claim.Engine && x.SourceId == claim.SourceId && x.ActorId == actorId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, completionUnknown ? "completion_unknown" : result.State)
                    .SetProperty(x => x.LastSeenAtUtc, (DateTime?)DateTime.UtcNow), ct);
            if (proven) await context.EngineArtifactLeases.Where(x => x.CompanyId == claim.CompanyId && x.ActorId == actorId && x.Kind == "collector" && x.ReleasedAtUtc == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.ReleasedAtUtc, (DateTime?)DateTime.UtcNow), ct);
            return;
        }
        var actorKind = claim.Operation == "start-log-collection" ? "collector" :
            claim.Operation == "configure-standby" ? "standby" : execution.TargetReservationSourceId != null ? "retained_target" : null;
        if (actorKind == null) return;
        var id = result.Details.TryGetProperty("collectionId", out var collection) ? collection.GetGuid() :
            result.Details.TryGetProperty("actorId", out var nativeActor) && nativeActor.ValueKind == JsonValueKind.String ? nativeActor.GetGuid() : claim.OperationId;
        if (!await context.EngineActors.AnyAsync(x => x.CompanyId == claim.CompanyId && x.ActorId == id, ct))
            context.EngineActors.Add(new EngineActor { CompanyId = claim.CompanyId, SourceId = claim.SourceId, ActorId = id,
                Engine = claim.Engine, Kind = actorKind, SnapshotId = execution.SnapshotId, State = result.State, LastSeenAtUtc = DateTime.UtcNow });
        if (execution.SnapshotId is { } snapshotId && !await context.EngineArtifactLeases.AnyAsync(x => x.CompanyId == claim.CompanyId &&
                x.ActorId == id && x.SnapshotCatalogId == snapshotId && x.Kind == actorKind && x.ReleasedAtUtc == null, ct))
            context.EngineArtifactLeases.Add(new EngineArtifactLease { CompanyId = claim.CompanyId, SnapshotCatalogId = snapshotId, ActorId = id, Kind = actorKind });
        await context.SaveChangesAsync(ct);
    }

    // Reconcile published host ports for existing native Docker databases (e.g. created before fixed port bindings)
    // in the background worker so read queries remain strictly AsNoTracking without agent calls or writes.
    private async Task ReconcileNativePublishedEndpointsAsync(CancellationToken ct)
    {
        if (dockerAgentRunner is null) return;
        var databases = await context.DatabaseInstances.AsNoTracking()
            .Where(d => (d.Provider == DatabaseProvider.Docker || d.Provider == DatabaseProvider.DockerClone) &&
                (d.Engine == DatabaseEngine.Mysql || d.Engine == DatabaseEngine.Mariadb ||
                 d.Engine == DatabaseEngine.Mongodb || d.Engine == DatabaseEngine.Cassandra) &&
                d.ContainerId != null && d.ContainerId != "")
            .Select(d => new { d.Id, d.CompanyId, d.Engine, d.ContainerId, d.Port, d.PublishedBindAddress, d.PublishedPort })
            .ToListAsync(ct);

        foreach (var db in databases)
        {
            var internalPort = db.Port is > 0 and <= 65535
                ? db.Port
                : db.Engine switch
                {
                    DatabaseEngine.Mysql or DatabaseEngine.Mariadb => 3306,
                    DatabaseEngine.Mongodb => 27017,
                    DatabaseEngine.Cassandra => 9042,
                    _ => 0
                };
            if (internalPort <= 0) continue;

            var live = await dockerAgentRunner.GetContainerPublishedEndpointAsync(db.ContainerId!, internalPort, ct);
            if (live is null || live.Port is < 1 or > 65535 || string.IsNullOrWhiteSpace(live.BindAddress)) continue;

            var normalizedBind = live.BindAddress.Trim();
            if (string.Equals(db.PublishedBindAddress, normalizedBind, StringComparison.Ordinal) &&
                db.PublishedPort == live.Port)
                continue;

            await context.DatabaseInstances
                .Where(d => d.Id == db.Id && d.CompanyId == db.CompanyId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(d => d.PublishedBindAddress, normalizedBind)
                    .SetProperty(d => d.PublishedPort, (int?)live.Port)
                    .SetProperty(d => d.UpdatedAt, (DateTime?)DateTime.UtcNow), ct);
        }
    }

    public async Task ReconcileAbsentMongoSnapshotsAsync(Guid? companyId, Guid? sourceId, CancellationToken ct)
    {
        if (operationRunner is null) return;
        var cutoff = DateTime.UtcNow.AddHours(-4);
        var recheck = DateTime.UtcNow.AddMinutes(-15);
        var onDemand = companyId.HasValue && sourceId.HasValue;
        var query = context.EngineOperationExecutions.AsNoTracking()
            .Where(x => x.Engine == "mongodb" && x.Operation == "snapshot" &&
                x.State == "completion_unknown" && x.ClaimId == null && x.NativeCompletedAtUtc == null &&
                x.ServerAgentBindingId == null && x.TargetReservationSourceId == null && x.SnapshotId == null &&
                (x.ErrorCode == "mongo_backup_path_not_writable" || x.ErrorCode == "mongo_operation_failed" ||
                 x.ErrorCode == "engine_job.native_completion_unverified" || x.NativeDispatchedAtUtc < cutoff));
        if (companyId.HasValue) query = query.Where(x => x.CompanyId == companyId.Value);
        if (sourceId.HasValue) query = query.Where(x => x.SourceId == sourceId.Value);
        if (!onDemand) query = query.Where(x => x.UpdatedAt == null || x.UpdatedAt < recheck);

        var candidates = await query.OrderBy(x => x.UpdatedAt ?? x.CreatedAt).Take(20).ToListAsync(ct);
        foreach (var execution in candidates)
        {
            var absent = await operationRunner.ConfirmMongoSnapshotAbsenceAsync(execution.CompanyId, execution.OperationId, ct);
            await using var tx = await Database.Database.BeginTransactionAsync(ct);
            await LockCompanyAsync(execution.CompanyId, ct);
            var row = context.EngineOperationExecutions.Where(x => x.Id == execution.Id && x.State == "completion_unknown" &&
                x.ClaimId == null && x.NativeCompletedAtUtc == null && x.SnapshotId == null);
            var now = DateTime.UtcNow;
            if (absent &&
                !await context.EngineSnapshots.AnyAsync(s => s.CompanyId == execution.CompanyId && s.SnapshotId == execution.OperationId, ct) &&
                !await context.EngineArtifactLeases.AnyAsync(l => l.CompanyId == execution.CompanyId &&
                    (l.ExecutionId == execution.Id || l.ActorId == execution.OperationId) && l.ReleasedAtUtc == null, ct))
            {
                var code = execution.ErrorCode == "mongo_backup_path_not_writable"
                    ? "mongo_backup_path_not_writable"
                    : "mongo_snapshot.reconciled_absent";
                if (await row.ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "failed").SetProperty(x => x.ErrorCode, code)
                    .SetProperty(x => x.UpdatedAt, (DateTime?)now), ct) == 1)
                    await SetJobAsync(execution.JobExecutionId, JobStatus.Failed, code, ct);
            }
            else
                await row.ExecuteUpdateAsync(s => s.SetProperty(x => x.UpdatedAt, (DateTime?)now), ct);
            await tx.CommitAsync(ct);
        }
    }

    private async Task ReconcileAbsentPhysicalSnapshotsAsync(CancellationToken ct)
    {
        // Without a terminal response, let the native dispatch claim window elapse before probing for absence.
        var cutoff = DateTime.UtcNow.AddHours(-4);
        // A probe that still finds artifacts touches UpdatedAt: re-probe at most every 15 minutes instead of every pass.
        var recheck = DateTime.UtcNow.AddMinutes(-15);
        var candidates = await context.EngineOperationExecutions.AsNoTracking()
            .Where(x => x.Operation == "physical-snapshot" && (x.Engine == "mysql" || x.Engine == "mariadb") &&
                (x.UpdatedAt == null || x.UpdatedAt < recheck) &&
                x.State == "completion_unknown" && x.ClaimId == null && x.NativeCompletedAtUtc == null &&
                x.ServerAgentBindingId == null && x.TargetReservationSourceId == null && x.SnapshotId == null &&
                (x.ErrorCode == "physical_snapshot.runtime_failed" || x.NativeDispatchedAtUtc < cutoff))
            .OrderBy(x => x.UpdatedAt ?? x.CreatedAt).Take(20).ToListAsync(ct);

        foreach (var execution in candidates)
        {
            var absent = await physicalSnapshots.ConfirmLocalAbsenceAsync(execution.CompanyId, execution.OperationId, ct);
            await using var tx = await Database.Database.BeginTransactionAsync(ct);
            await LockCompanyAsync(execution.CompanyId, ct);
            var row = context.EngineOperationExecutions.Where(x => x.Id == execution.Id && x.State == "completion_unknown" &&
                x.ClaimId == null && x.NativeCompletedAtUtc == null && x.SnapshotId == null);
            var now = DateTime.UtcNow;
            if (absent &&
                !await context.EngineSnapshots.AnyAsync(s => s.CompanyId == execution.CompanyId && s.SnapshotId == execution.OperationId, ct) &&
                !await context.EngineArtifactLeases.AnyAsync(l => l.CompanyId == execution.CompanyId &&
                    (l.ExecutionId == execution.Id || l.ActorId == execution.OperationId) && l.ReleasedAtUtc == null, ct))
            {
                const string code = "physical_snapshot.reconciled_absent";
                if (await row.ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "failed").SetProperty(x => x.ErrorCode, code)
                    .SetProperty(x => x.UpdatedAt, (DateTime?)now), ct) == 1)
                    await SetJobAsync(execution.JobExecutionId, JobStatus.Failed, code, ct);
            }
            else
                await row.ExecuteUpdateAsync(s => s.SetProperty(x => x.UpdatedAt, (DateTime?)now), ct);
            await tx.CommitAsync(ct);
        }
    }

    // Releases up to v0.1.172 stored definitive Cassandra refusals (raised before any runtime existed) as completion_unknown,
    // blocking re-run and deletion forever. The stable code proves no native effect: settle them as failed.
    private async Task ReconcileDefinitiveCassandraRefusalsAsync(CancellationToken ct)
    {
        var stuck = await context.EngineOperationExecutions.AsNoTracking().Where(x => x.Engine == "cassandra" &&
                x.State == "completion_unknown" && x.ClaimId == null && x.TargetReservationSourceId == null && x.ErrorCode != null)
            .Take(100).ToListAsync(ct);
        foreach (var execution in stuck.Where(x => DunckOps.Application.Common.Helpers.CassandraOperationErrors.DefinitiveRefusal(x.Operation, x.ErrorCode)))
        {
            if (await context.EngineOperationExecutions.Where(x => x.Id == execution.Id && x.State == "completion_unknown" && x.ClaimId == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "failed"), ct) == 1)
                await ReleaseNoEffectsAsync(execution, ct);
        }
    }

    private async Task ReleaseNoEffectsAsync(EngineOperationExecution execution, CancellationToken ct)
    {
        await context.EngineArtifactLeases.Where(x => x.ExecutionId == execution.Id && x.ReleasedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ReleasedAtUtc, (DateTime?)DateTime.UtcNow), ct);
        if (execution.TargetReservationSourceId is not { } reservation || execution.NativeDispatchedAtUtc != null) return;
        await using var lease = await quotaLock.AcquireAsync(execution.CompanyId, ct);
        await context.EngineSources.Where(x => x.Id == reservation && x.CompanyId == execution.CompanyId &&
                x.ReservationOwnerExecutionId == execution.Id && x.OriginSourceId == execution.SourceId &&
                x.IsRestoreTarget && x.IsActive && x.State == "reserved" &&
                !context.EngineOperationExecutions.Any(other => other.CompanyId == execution.CompanyId &&
                    (other.TargetReservationSourceId == reservation || other.SourceId == reservation) &&
                    (other.NativeDispatchedAtUtc != null || other.Id != execution.Id && other.State != "cancelled" && other.State != "failed")) &&
                !context.EngineActors.Any(actor => actor.CompanyId == execution.CompanyId &&
                    (actor.SourceId == reservation || actor.ContainerId == x.ContainerId) && actor.State != "stopped"))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, false)
                .SetProperty(x => x.State, "released")
                .SetProperty(x => x.ReservationOwnerExecutionId, (Guid?)null), ct);
        await lease.CommitAsync(ct);
    }

    private Task<int> SetJobAsync(Guid jobId, JobStatus status, string? error, CancellationToken ct) =>
        context.JobExecutions.Where(x => x.Id == jobId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, status)
            .SetProperty(x => x.ErrorMessage, error).SetProperty(x => x.FinishedAt, (DateTime?)DateTime.UtcNow), ct);

    internal Task LockCompanyAsync(Guid companyId, CancellationToken ct) =>
        Database.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({BitConverter.ToInt64(companyId.ToByteArray(), 0)})", ct);

    private static EngineJobView View(EngineOperationExecution x)
    {
        var state = x.State;
        // Operation callers can retry before dispatch or after a definitive refusal from the agent.
        string? code = x.ErrorCode is "engine_operation.busy" or "collector_failed_stopped" or "physical_snapshot.reconciled_absent" ||
            x.NativeDispatchedAtUtc is null && EngineJobExecutor.IsTransientAdmission(x.ErrorCode) ? x.ErrorCode : null;
        if (x.Engine == "cassandra")
        {
            if (DunckOps.Application.Common.Helpers.CassandraOperationErrors.Known(x.ErrorCode)) code = x.ErrorCode;
            if (x.ResultJson is not null)
            {
                using var result = JsonDocument.Parse(x.ResultJson);
                if (x.Operation == "snapshot" && x.State == "completed" &&
                    result.RootElement.GetProperty("state").GetString() == "waiting-for-schema")
                {
                    state = "waiting-for-schema";
                    code = "cassandra_waiting_for_schema";
                }
                else if (result.RootElement.TryGetProperty("code", out var detail) && detail.ValueKind == JsonValueKind.String &&
                    DunckOps.Application.Common.Helpers.CassandraOperationErrors.Known(detail.GetString())) code = detail.GetString();
            }
        }
        return new(x.JobExecutionId, x.OperationId, x.SourceId, x.Engine, x.Operation, state, x.CreatedAt,
            x.State is "completed" or "failed" or "cancelled" ? x.UpdatedAt : null)
            { TargetSourceId = x.TargetReservationSourceId, NativeDispatchedAtUtc = x.NativeDispatchedAtUtc, Code = code };
    }

    private static string ResolveQueue(string operation) => operation is "physical-snapshot" or "snapshot" or "recover-local" ? "backup" :
        operation is "restore" or "verify-restore" or "restore-pitr" ? "restore" : "replication";

    private static string ComputeCanonicalParametersHash(IDictionary<string, JsonElement> parameters)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            WriteCanonicalObject(writer, parameters);
            writer.Flush();
        }
        var bytes = System.Security.Cryptography.SHA256.HashData(stream.GetBuffer().AsSpan(0, checked((int)stream.Length)));
        return Convert.ToHexStringLower(bytes);
    }

    private static void WriteCanonicalObject(Utf8JsonWriter writer, IEnumerable<KeyValuePair<string, JsonElement>> properties)
    {
        writer.WriteStartObject();
        foreach (var (name, value) in properties.Where(x => !IsCredentialKey(x.Key)).OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            writer.WritePropertyName(name);
            WriteCanonicalValue(writer, value);
        }
        writer.WriteEndObject();
    }

    private static void WriteCanonicalValue(Utf8JsonWriter writer, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                WriteCanonicalObject(writer, value.EnumerateObject().Select(p => new KeyValuePair<string, JsonElement>(p.Name, p.Value)));
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray()) WriteCanonicalValue(writer, item);
                writer.WriteEndArray();
                break;
            default:
                value.WriteTo(writer);
                break;
        }
    }

    private static bool IsCredentialKey(string key) =>
        key.EndsWith("password", StringComparison.OrdinalIgnoreCase) ||
        key.EndsWith("secret", StringComparison.OrdinalIgnoreCase) ||
        key.EndsWith("token", StringComparison.OrdinalIgnoreCase) ||
        key.EndsWith("key", StringComparison.OrdinalIgnoreCase);
}
