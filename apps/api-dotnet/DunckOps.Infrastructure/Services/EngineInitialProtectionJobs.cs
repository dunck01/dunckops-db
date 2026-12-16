using DunckOps.Application.Common.Helpers;
using System.Text.Json;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace DunckOps.Infrastructure.Services;

public sealed partial class EngineInitialProtectionJobs(
    IEngineDbContext context,
    IEncryptionService encryption,
    IBackgroundJobService background,
    IEngineJobPersistence persistence,
    IEngineJobAdmission admission,
    EngineJobExecutor executor,
    IEngineProvisioningCapabilities provisioning,
    IConfiguration configuration,
    IEngineOperationRunner runner,
    ILogger<EngineInitialProtectionJobs> logger) : IEngineInitialProtectionJobs
{
    // Lower camel case keeps the job payload consistent with the rest of the API surface
    // that the web client inspects by engine.
    private sealed record Payload(Guid DatabaseId, Guid SourceId, Guid UserId, string Engine, string? Version, bool Consent, DateTime ExpiresAtUtc);

    private static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);

    public async Task<EngineInitialProtectionSchedule> ScheduleAsync(EngineInitialProtectionRequest request, CancellationToken cancellationToken)
    {
        if (request.Engine is not ("mysql" or "mariadb" or "mongodb" or "cassandra"))
            return new(null, "protection_not_applicable");
        var existing = await context.JobExecutions.AsNoTracking()
            .Where(job => job.CompanyId == request.CompanyId && job.Type == "engine_initial_protection" && job.PayloadJson != null &&
                (job.PayloadJson.Contains($"\"databaseId\":\"{request.DatabaseId:D}\"") || job.PayloadJson.Contains($"\"DatabaseId\":\"{request.DatabaseId:D}\"")))
            .OrderByDescending(job => job.CreatedAt)
            .Select(job => new { job.Id, job.Status, job.ResultJson, job.PayloadJson })
            .FirstOrDefaultAsync(cancellationToken);
        if (existing != null && Matches(request.DatabaseId, existing.PayloadJson))
            return new(existing.Id, PhaseOf(existing.ResultJson) ?? (existing.Status == JobStatus.Pending ? "protection_scheduled" : "protection_running"));

        var job = new JobExecution
        {
            CompanyId = request.CompanyId,
            ProjectId = request.ProjectId,
            Type = "engine_initial_protection",
            Status = JobStatus.Pending,
            QueueName = "backup",
            MaxRetries = 0,
            PayloadJson = JsonSerializer.Serialize(new Payload(request.DatabaseId, request.SourceId, request.UserId, request.Engine,
                request.Version, request.Consent, DateTime.UtcNow.AddHours(24)), PayloadJson),
            ResultJson = Result("protection_scheduled", null)
        };
        context.JobExecutions.Add(job);
        await context.SaveChangesAsync(cancellationToken);
        try { background.EnqueueExecutionJob(job.Id, "backup"); }
        catch { /* A linha pendente permanece elegível para reconciliação. Não criar outro job. */ }
        return new(job.Id, "protection_scheduled");
    }

    public async Task<EngineInitialProtectionSchedule> RestartAsync(EngineInitialProtectionRequest request, CancellationToken ct)
    {
        if (request.Engine is not ("cassandra" or "mysql" or "mariadb" or "mongodb") || !request.Consent) throw new InvalidOperationException("protection_restart_invalid");
        if (request.Engine == "mongodb")
            await persistence.ReconcileAbsentMongoSnapshotsAsync(request.CompanyId, request.SourceId, ct);
        // Serialize with native admission/collector reservations, including after API/agent restarts.
        var db = (DbContext)context;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({BitConverter.ToInt64(request.CompanyId.ToByteArray(), 0)})", ct);
        var jobs = await context.JobExecutions.AsNoTracking().Where(j => j.CompanyId == request.CompanyId &&
            j.Type == "engine_initial_protection" && j.PayloadJson != null &&
            (j.PayloadJson.Contains($"\"databaseId\":\"{request.DatabaseId:D}\"") || j.PayloadJson.Contains($"\"DatabaseId\":\"{request.DatabaseId:D}\"")))
            .OrderByDescending(j => j.CreatedAt).ToListAsync(ct);
        // An uncertain phase is only binding while its evidence is unresolved: the execution/actor checks below cover it.
        if (jobs.Any(j => j.Status is JobStatus.Pending or JobStatus.Running or JobStatus.Paused or JobStatus.PauseRequested or JobStatus.CancellationRequested) ||
            await context.EngineActors.AsNoTracking().AnyAsync(a => a.CompanyId == request.CompanyId && a.SourceId == request.SourceId &&
                a.State != "stopped" && a.State != "removed" && (a.State != "failed" ||
                    context.EngineArtifactLeases.Any(l => l.CompanyId == request.CompanyId && l.ActorId == a.ActorId && l.ReleasedAtUtc == null)), ct) ||
            await context.EngineOperationExecutions.AsNoTracking().AnyAsync(e => e.CompanyId == request.CompanyId && e.SourceId == request.SourceId &&
                e.State != "completed" && e.State != "failed" && e.State != "cancelled", ct))
            throw new DunckOps.Application.Common.Exceptions.ConflictException(LocalizedText.Select(
                "Há uma cadeia ativa ou operação pendente de reconciliação. Encerre e reconcilie antes de reiniciar a proteção.",
                "A chain is active or an operation needs reconciliation. Stop and reconcile it before re-running protection."), "engine_protection.active");
        // Requeue the existing terminal job; its native executions and catalog evidence remain untouched.
        var job = jobs.FirstOrDefault() ?? throw new DunckOps.Application.Common.Exceptions.NotFoundException(LocalizedText.Select("Job de proteção não encontrado.", "Protection job not found."));
        await context.JobExecutions.Where(j => j.Id == job.Id).ExecuteUpdateAsync(s => s
            .SetProperty(j => j.Status, JobStatus.Pending).SetProperty(j => j.RetryCount, 0)
            .SetProperty(j => j.StartedAt, (DateTime?)null).SetProperty(j => j.FinishedAt, (DateTime?)null)
            .SetProperty(j => j.ErrorMessage, (string?)null).SetProperty(j => j.ResultJson, Result("protection_scheduled", null))
            .SetProperty(j => j.PayloadJson, JsonSerializer.Serialize(new Payload(request.DatabaseId, request.SourceId, request.UserId,
                request.Engine, request.Version, true, DateTime.UtcNow.AddHours(24)), PayloadJson)), ct);
        await tx.CommitAsync(ct);
        try { background.EnqueueExecutionJob(job.Id, "backup"); }
        catch { /* Durable Pending is picked up by the existing reconciler. */ }
        return new(job.Id, "protection_scheduled");
    }

    public async Task<EngineInitialProtectionView> DescribeAsync(Guid companyId, Guid databaseId, CancellationToken cancellationToken)
    {
        var job = await context.JobExecutions.AsNoTracking()
            .Where(item => item.CompanyId == companyId && item.Type == "engine_initial_protection" && item.PayloadJson != null &&
                (item.PayloadJson.Contains($"\"databaseId\":\"{databaseId:D}\"") || item.PayloadJson.Contains($"\"DatabaseId\":\"{databaseId:D}\"")))
            .OrderByDescending(item => item.CreatedAt)
            .Select(item => new { item.Id, item.Status, item.ResultJson, item.ErrorMessage, item.PayloadJson })
            .FirstOrDefaultAsync(cancellationToken);
        if (job == null || !Matches(databaseId, job.PayloadJson)) return new(null, null, null);
        var phase = PhaseOf(job.ResultJson) ?? job.Status switch
        {
            JobStatus.Pending => "protection_scheduled",
            JobStatus.Running => "protection_running",
            JobStatus.DeadLetter => "protection_reconciliation_required",
            _ => "protection_incomplete"
        };
        return new(job.Id, phase, CassandraOperationErrors.Known(job.ErrorMessage) ? CassandraOperationErrors.Message(job.ErrorMessage!) : job.ErrorMessage is null ? null : LocalizeProtectionMessage(job.ErrorMessage))
        { NextAttemptAtUtc = NextAttempt(job.ResultJson) };
    }

    public async Task<EngineInitialProtectionView> ExecuteAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var job = await context.JobExecutions.AsNoTracking().SingleAsync(item => item.Id == jobId && item.Type == "engine_initial_protection" && item.Status == JobStatus.Running, cancellationToken);
        var payload = JsonSerializer.Deserialize<Payload>(job.PayloadJson ?? "", PayloadJson) ?? throw new InvalidOperationException("engine_initial_protection.payload_invalid");
        if (payload.ExpiresAtUtc <= DateTime.UtcNow && !WaitingPhase(payload.Engine, PhaseOf(job.ResultJson)))
            return await Finish(jobId, false, "protection_configuration_blocked", "A proteção inicial expirou antes do despacho. O banco foi preservado e nenhuma captura nova será repetida automaticamente.");
        if ((payload.Engine == "cassandra" || PhaseOf(job.ResultJson) == "protection_waiting_for_source") && !RetryDue(job.ResultJson))
            return new(jobId, PhaseOf(job.ResultJson), job.ErrorMessage) { Deferred = true, ResultJson = job.ResultJson };
        if (PhaseOf(job.ResultJson) is "protection_reconciliation_required")
            return await Finish(jobId, false, "protection_reconciliation_required", UncertainMessage);

        if (!payload.Consent)
            return await Finish(jobId, false, "protection_not_consented", "Banco criado sem autorização de I/O e locks da proteção inicial. Nenhuma captura foi despachada. O banco não está protegido.");
        if (!Supported(payload.Engine, payload.Version))
            return await Finish(jobId, false, "protection_profile_unsupported", "Banco preservado. A versão ou o perfil não admite a proteção automática desta publicação. O banco não foi marcado como protegido.");
        if (!FlagsReady(payload.Engine))
            return await Finish(jobId, false, "protection_configuration_blocked", "Banco preservado. A proteção inicial está bloqueada pela configuração da instalação. Nenhuma captura foi despachada.");

        var checkpoint = ReadAdmissionCheckpoint(job.ResultJson, "protection_scheduled");
        // A database on a remote server is checked by its own agent, which pulls the runtime images of its release on demand.
        var remoteDatabase = await context.DatabaseInstances.AsNoTracking().AnyAsync(d => d.Id == payload.DatabaseId &&
            d.CompanyId == job.CompanyId && d.Provider == DunckOps.Domain.Enums.DatabaseProvider.RemoteAgent, cancellationToken);
        IReadOnlyDictionary<string, EngineProvisioningCapability> capabilities;
        try { capabilities = remoteDatabase ? RemoteCapabilities(payload.Engine, payload.Version) : await provisioning.GetAsync(job.CompanyId, cancellationToken); }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested &&
            EngineJobExecutor.IsTransientAdmission(EngineJobExecutor.SafeFailureCode(ex)))
        {
            logger.LogWarning(ex, "Engine readiness admission failed for protection {JobId}", jobId);
            return await Defer(jobId, "protection_scheduled", EngineJobExecutor.SafeFailureCode(ex),
                snapshotId: checkpoint.SnapshotId, snapshotVerified: checkpoint.Verified);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch { return await Finish(jobId, false, "protection_configuration_blocked", "Banco preservado. As imagens ou capacidades do agente não puderam ser confirmadas. Nenhuma captura foi despachada."); }
        if (!ImageReady(capabilities, payload.Engine, payload.Version))
            return await Finish(jobId, false, "protection_configuration_blocked", "Banco preservado. A imagem da versão suportada não está disponível no agente. Nenhuma captura foi despachada.");

        var source = await context.EngineSources.AsNoTracking().SingleOrDefaultAsync(item => item.CompanyId == job.CompanyId && item.Id == payload.SourceId && item.DatabaseInstanceId == payload.DatabaseId && item.Engine == payload.Engine && item.State == "active" && item.IsActive, cancellationToken);
        if (source?.CredentialSecretId is not { } secretId)
            return await Finish(jobId, false, "protection_admission_failed", "Banco preservado. A origem registrada não está ativa para proteção inicial. Nenhuma captura foi despachada.");
        var secret = await context.Secrets.AsNoTracking().SingleAsync(item => item.Id == secretId && item.CompanyId == job.CompanyId, cancellationToken);
        using var credentials = JsonDocument.Parse(encryption.Decrypt(secret.EncryptedValue));
        var username = credentials.RootElement.GetProperty("username").GetString()!;
        var password = credentials.RootElement.GetProperty("password").GetString()!;

        // Cassandra operates per keyspace: the managed keyspace is the database name registered at creation.
        var keyspace = payload.Engine == "cassandra"
            ? await context.DatabaseInstances.AsNoTracking().Where(item => item.Id == payload.DatabaseId && item.CompanyId == job.CompanyId)
                .Select(item => item.DatabaseName).SingleOrDefaultAsync(cancellationToken)
            : null;
        if (payload.Engine == "cassandra" && string.IsNullOrWhiteSpace(keyspace))
            return await Finish(jobId, false, "protection_admission_failed", "Banco preservado. O keyspace registrado não foi encontrado. Nenhuma captura foi despachada.");

        var snapshotId = checkpoint.SnapshotId ?? Guid.NewGuid();
        if (checkpoint.SnapshotId is null)
        {
            await SavePhase(jobId, "protection_running", snapshotId);
            var snapshot = payload.Engine == "cassandra"
                ? new EngineJobSubmission(job.CompanyId, payload.UserId, source.Id, payload.Engine, "snapshot",
                    JsonSerializer.SerializeToElement(new { sourceContainer = source.ContainerId, keyspace, username, password }), source.StorageConfigId, true, snapshotId)
                : payload.Engine == "mongodb"
                ? new EngineJobSubmission(job.CompanyId, payload.UserId, source.Id, payload.Engine, "snapshot",
                    JsonSerializer.SerializeToElement(new { sourceContainer = source.ContainerId, replicaSet = "rs0", username, password }), source.StorageConfigId, true, snapshotId)
                : new EngineJobSubmission(job.CompanyId, payload.UserId, source.Id, payload.Engine, "physical-snapshot",
                    JsonSerializer.SerializeToElement(new { sourceContainer = source.ContainerId, username, password, allowBriefLocks = true }), source.StorageConfigId, true, snapshotId);
            var captured = await RunStep(snapshot, cancellationToken);
            if (SourceDown(captured)) return await WaitForSource(jobId, job.ResultJson);
            if (RetryableRefusal(captured))
                return await Defer(jobId, "protection_scheduled", refusedCode!);
            if (captured == StepResult.WaitingForSchema || (captured == StepResult.Refused && refusedCode == "schema_changed_during_snapshot"))
                return await Defer(jobId, "protection_waiting_for_schema", "cassandra_waiting_for_schema", schemaWaitAttempt: Math.Min(SchemaWaitAttempt(job.ResultJson) + 1, 3));
            if (captured == StepResult.Refused)
                return await Finish(jobId, false, CassandraOperationErrors.AdmissionRefusal(refusedCode) ? "protection_admission_failed" : "protection_keyspace_unsupported", refusedCode!);
            // The snapshot finished on the agent and only the upload to storage is pending (retried every minute): wait for it.
            if (captured == StepResult.Uncertain && await PublicationPendingAsync(job.CompanyId, snapshotId, cancellationToken))
                return await Defer(jobId, "protection_scheduled", "engine_job.publication_pending", snapshotId: snapshotId);
            if (captured != StepResult.Completed)
                return await Finish(jobId, false, captured == StepResult.Uncertain ? "protection_reconciliation_required" : "protection_admission_failed",
                    captured == StepResult.Uncertain ? UncertainMessage : "Banco preservado. A captura inicial não foi admitida. Nenhuma repetição automática será feita.");
        }

        if (!checkpoint.Verified && checkpoint.SnapshotId is { } resumed && await PublicationPendingAsync(job.CompanyId, resumed, cancellationToken))
            return await Defer(jobId, "protection_scheduled", "engine_job.publication_pending", snapshotId: resumed);
        if (!checkpoint.Verified)
        {
            var verifyId = Guid.NewGuid();
            var verify = payload.Engine is "mongodb" or "cassandra"
                ? new EngineJobSubmission(job.CompanyId, payload.UserId, source.Id, payload.Engine, "verify-restore",
                    JsonSerializer.SerializeToElement(new { snapshotId }), null, false, verifyId)
                : new EngineJobSubmission(job.CompanyId, payload.UserId, source.Id, payload.Engine, "verify-restore",
                    JsonSerializer.SerializeToElement(new { snapshotId, username, password }), null, false, verifyId);
            var verified = await RunStep(verify, cancellationToken);
            if (SourceDown(verified)) return await WaitForSource(jobId, job.ResultJson);
            if (RetryableRefusal(verified))
                return await Defer(jobId, "protection_scheduled", refusedCode!, snapshotId: snapshotId);
            if (verified == StepResult.Refused)
                return await Finish(jobId, false, "protection_admission_failed", refusedCode!);
            if (verified != StepResult.Completed)
                return await Finish(jobId, false, verified == StepResult.Uncertain ? "protection_reconciliation_required" : "protection_admission_failed",
                    verified == StepResult.Uncertain ? UncertainMessage : "A captura foi catalogada, mas a verificação de restauração não foi admitida. Não repita a captura. O banco foi preservado. Não trate como pronto para produção.");
        }

        var collectionId = Guid.NewGuid();
        var collection = payload.Engine == "cassandra"
            ? new EngineJobSubmission(job.CompanyId, payload.UserId, source.Id, payload.Engine, "start-log-collection",
                JsonSerializer.SerializeToElement(new { sourceContainer = source.ContainerId, keyspace, username, password, snapshotId }), null, false, collectionId)
            : payload.Engine == "mongodb"
            ? new EngineJobSubmission(job.CompanyId, payload.UserId, source.Id, payload.Engine, "start-log-collection",
                JsonSerializer.SerializeToElement(new { sourceContainer = source.ContainerId, replicaSet = "rs0", username, password, snapshotId }), null, false, collectionId)
            : new EngineJobSubmission(job.CompanyId, payload.UserId, source.Id, payload.Engine, "start-log-collection",
                JsonSerializer.SerializeToElement(new { snapshotId, sourceContainer = source.ContainerId, username, password }), null, false, collectionId);
        var started = await RunStep(collection, cancellationToken);
        if (SourceDown(started)) return await WaitForSource(jobId, job.ResultJson);
        if (RetryableRefusal(started))
            return await Defer(jobId, "protection_scheduled", refusedCode!, snapshotId: snapshotId, snapshotVerified: true);
        if (started == StepResult.Refused)
            return await Finish(jobId, false, "protection_admission_failed", refusedCode!);
        if (payload.Engine == "cassandra" && started != StepResult.Completed)
        {
            // A lost start response is never retried blindly. Only an owned final manifest can authorize renewal.
            var target = await SourceTarget(source, cancellationToken);
            var status = await runner.ExecuteAsync("cassandra", "collection-status",
                new(job.CompanyId, Guid.NewGuid(), JsonSerializer.SerializeToElement(new { collectionId })) { Target = target }, cancellationToken);
            if (status.StatusCode == 200 && status.Result.State == "failed" &&
                CassandraOperationErrors.RenewChain(status.Result.Details.GetProperty("code").GetString()))
            {
                var stopped = await RunStep(new(job.CompanyId, payload.UserId, source.Id, "cassandra", "stop-log-collection",
                    JsonSerializer.SerializeToElement(new { collectionId }), null, false, Guid.NewGuid()), cancellationToken);
                if (stopped == StepResult.Completed)
                    return await Defer(jobId, "protection_chain_rebuilding", status.Result.Details.GetProperty("code").GetString()!);
            }
        }
        if (started != StepResult.Completed)
            return await Finish(jobId, false, started == StepResult.Uncertain ? "protection_reconciliation_required" : "protection_admission_failed",
                started == StepResult.Uncertain ? UncertainMessage : "A restauração de ensaio foi verificada, mas a coleta contínua não foi admitida. Não repita a captura. Não trate como pronto para produção.");
        return await Finish(jobId, true, "protection_collection_started", "Restauração de ensaio verificada e coleta contínua iniciada. Início da coleta não comprova cobertura nem produção. Não trate como pronto para produção.", collectionId);
    }

    // Runs once when the worker starts. A protection job still Running from before that start lost its process (host
    // reboot or worker restart) and Hangfire's redelivery skips it because it is no longer Pending. Requeue it only when
    // every native step it dispatched is terminal and no collector was started: then repeating the base is safe.
    // Otherwise it keeps the stale path (reconciliation required), never a blind repeat.
    [Hangfire.AutomaticRetry(Attempts = 0)]
    public async Task RecoverInterruptedAsync(DateTime workerStartedAtUtc, CancellationToken cancellationToken)
    {
        await persistence.FailInterruptedVerificationsAsync(workerStartedAtUtc, cancellationToken);
        var orphans = await context.JobExecutions.AsNoTracking().Where(job => job.Type == "engine_initial_protection" &&
            job.Status == JobStatus.Running && job.StartedAt < workerStartedAtUtc).Take(100).ToListAsync(cancellationToken);
        foreach (var job in orphans)
        {
            Payload? payload;
            try { payload = JsonSerializer.Deserialize<Payload>(job.PayloadJson ?? "", PayloadJson); }
            catch (JsonException) { continue; }
            if (payload is null) continue;
            var steps = context.EngineOperationExecutions.AsNoTracking().Where(e => e.CompanyId == job.CompanyId &&
                e.SourceId == payload.SourceId && e.CreatedAt >= job.StartedAt);
            if (await steps.AnyAsync(e => e.State != "completed" && e.State != "failed" && e.State != "cancelled" ||
                    e.Operation == "start-log-collection" && e.State == "completed", cancellationToken)) continue;
            var json = JsonSerializer.Serialize(new { phase = "protection_chain_rebuilding", code = "worker_restarted", operationId = (Guid?)null,
                retryAtUtc = DateTime.UtcNow, productionReady = false, protectedDatabase = false });
            await context.JobExecutions.Where(j => j.Id == job.Id && j.Status == JobStatus.Running && j.StartedAt == job.StartedAt)
                .ExecuteUpdateAsync(setters => setters.SetProperty(j => j.Status, JobStatus.Pending)
                    .SetProperty(j => j.ResultJson, json).SetProperty(j => j.FinishedAt, (DateTime?)null), cancellationToken);
            logger.LogWarning("Protection job {JobId} was interrupted by a worker restart and was requeued.", job.Id);
        }
        // A recurring verification that lost its process would show "running" forever and block "Verify now".
        // Close it truthfully: failed when its steps are terminal, reconciliation required while one is still uncertain.
        var verifications = await context.JobExecutions.AsNoTracking().Where(job => job.Type == VerificationType &&
            job.Status == JobStatus.Running && job.StartedAt < workerStartedAtUtc).Take(100).ToListAsync(cancellationToken);
        foreach (var job in verifications)
        {
            VerificationPayload? payload;
            try { payload = JsonSerializer.Deserialize<VerificationPayload>(job.PayloadJson ?? "", PayloadJson); }
            catch (JsonException) { continue; }
            if (payload is null) continue;
            var uncertain = await context.EngineOperationExecutions.AsNoTracking().AnyAsync(e => e.CompanyId == job.CompanyId &&
                e.SourceId == payload.SourceId && e.CreatedAt >= job.StartedAt &&
                e.State != "completed" && e.State != "failed" && e.State != "cancelled", cancellationToken);
            var code = uncertain ? "engine_job.native_completion_unknown" : "engine_job.interrupted_by_restart";
            var json = Result(uncertain ? "verification_reconciliation_required" : "verification_failed", null);
            await context.JobExecutions.Where(j => j.Id == job.Id && j.Status == JobStatus.Running && j.StartedAt == job.StartedAt)
                .ExecuteUpdateAsync(setters => setters.SetProperty(j => j.Status, uncertain ? JobStatus.DeadLetter : JobStatus.Failed)
                    .SetProperty(j => j.ResultJson, json).SetProperty(j => j.ErrorMessage, code)
                    .SetProperty(j => j.FinishedAt, (DateTime?)DateTime.UtcNow), cancellationToken);
        }
    }

    [Hangfire.AutomaticRetry(Attempts = 0)]
    public async Task ReconcileAsync(CancellationToken cancellationToken)
    {
        var pending = await context.JobExecutions.AsNoTracking()
            .Where(job => job.Type == "engine_initial_protection" && job.Status == JobStatus.Pending)
            .OrderBy(job => job.CreatedAt).Take(100).ToListAsync(cancellationToken);
        foreach (var job in pending)
        {
            Payload? payload;
            try { payload = JsonSerializer.Deserialize<Payload>(job.PayloadJson ?? "", PayloadJson); }
            catch (JsonException) { continue; }
            if (payload is null || !RetryDue(job.ResultJson)) continue;
            if (payload.ExpiresAtUtc <= DateTime.UtcNow && !WaitingPhase(payload.Engine, PhaseOf(job.ResultJson)))
            {
                await Finish(job.Id, false, "protection_configuration_blocked", "A proteção inicial expirou antes do despacho. O banco foi preservado e nenhuma captura nova será repetida automaticamente.");
                continue;
            }
            try { background.EnqueueExecutionJob(job.Id, job.QueueName); }
            catch { /* A linha pendente continua sendo a intenção durável. */ }
        }
        var cutoff = DateTime.UtcNow.AddHours(-8);
        var stale = await context.JobExecutions.Where(job => job.Type == "engine_initial_protection" && job.Status == JobStatus.Running && job.StartedAt < cutoff)
            .ToListAsync(cancellationToken);
        foreach (var job in stale)
        {
            job.Status = JobStatus.DeadLetter;
            job.ErrorMessage = UncertainMessage;
            job.ResultJson = Result("protection_reconciliation_required", null);
            job.FinishedAt = DateTime.UtcNow;
        }
        if (stale.Count > 0) await context.SaveChangesAsync(cancellationToken);
    }

    private async Task<StepResult> RunStep(EngineJobSubmission submission, CancellationToken cancellationToken)
    {
        refusedCode = null;
        try
        {
            await admission.ValidateAsync(submission, cancellationToken);
            var native = await persistence.CreateAsync(submission, cancellationToken);
            await executor.ExecuteAsync(native.JobId, cancellationToken);
        }
        catch (DunckOps.Application.Common.Exceptions.ForbiddenException down) when (down.Code == "engine_source.not_running")
        {
            // Refused at admission, before any native effect: the source container is stopped.
            refusedCode = "engine_source.not_running";
            return StepResult.Refused;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            if (!await RetryPublicationAsync(submission.JobId, cancellationToken))
            {
                var observed = await persistence.GetAsync(submission.CompanyId, submission.JobId ?? Guid.Empty, cancellationToken);
                // Retry only before dispatch or after a definitive refusal from the agent.
                var code = observed?.Code ?? EngineJobExecutor.SafeFailureCode(ex);
                if ((observed is null || observed.State == "failed") && RetryableAdmission(code))
                {
                    if (observed is null) logger.LogWarning(ex, "Engine admission failed for {Operation} on source {SourceId}", submission.Operation, submission.SourceId);
                    refusedCode = code;
                    return StepResult.Refused;
                }
                return observed?.NativeDispatchedAtUtc != null || ex.Message.Contains("completion_unknown", StringComparison.Ordinal)
                    ? StepResult.Uncertain : StepResult.AdmissionFailed;
            }
        }
        var completed = await persistence.GetAsync(submission.CompanyId, submission.JobId ?? Guid.Empty, cancellationToken);
        if (submission.Engine == "mongodb" && submission.Operation == "snapshot" && completed?.State == "completion_unknown")
        {
            await persistence.ReconcileAbsentMongoSnapshotsAsync(submission.CompanyId, submission.SourceId, cancellationToken);
            completed = await persistence.GetAsync(submission.CompanyId, submission.JobId ?? Guid.Empty, cancellationToken);
        }
        if (completed?.State == "waiting-for-schema" && submission.Engine == "cassandra") return StepResult.WaitingForSchema;
        // A fixed preflight/admission refusal is definitive, not an uncertain completion.
        if (submission.Engine == "cassandra" && completed?.State == "failed" && CassandraOperationErrors.DefinitiveRefusal(submission.Operation, completed.Code))
        {
            refusedCode = completed!.Code;
            return StepResult.Refused;
        }
        if (submission.Engine == "mongodb" && completed?.State == "failed" &&
            completed.Code is "mongo_backup_path_not_writable" or "mongo_snapshot.reconciled_absent")
        {
            refusedCode = completed.Code;
            return StepResult.AdmissionFailed;
        }
        if (completed?.State == "completed") return StepResult.Completed;
        // Another operation held the agent gate: nothing ran. The protection is retried later, never dead-lettered.
        if (completed?.State == "failed" && RetryableAdmission(completed.Code))
        {
            refusedCode = completed.Code;
            return StepResult.Refused;
        }
        return completed?.NativeDispatchedAtUtc != null ? StepResult.Uncertain : StepResult.AdmissionFailed;
    }

    // The native step finished but its catalog publication failed (e.g. while other engine operations ran in parallel).
    // Publication is claimed and idempotent and never replays native work, so retry it instead of dead-lettering a
    // finished capture. True when the step ends published.
    private async Task<bool> RetryPublicationAsync(Guid? jobId, CancellationToken ct)
    {
        if (jobId is not { } id) return false;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var state = await context.EngineOperationExecutions.AsNoTracking().Where(x => x.JobExecutionId == id)
                .Select(x => x.State).SingleOrDefaultAsync(ct);
            if (state == "completed") return true;
            if (state is not ("native_completed" or "publishing")) return false;
            await Task.Delay(TimeSpan.FromSeconds(2 << attempt), ct);
            try { await persistence.PublishNativeCompletionAsync(id, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { }
        }
        return await context.EngineOperationExecutions.AsNoTracking().AnyAsync(x => x.JobExecutionId == id && x.State == "completed", ct);
    }

    private Task<bool> PublicationPendingAsync(Guid companyId, Guid snapshotId, CancellationToken ct) =>
        context.EngineOperationExecutions.AsNoTracking().AnyAsync(x => x.CompanyId == companyId && x.OperationId == snapshotId &&
            (x.State == "native_completed" || x.State == "publishing"), ct);

    private static bool RetryableAdmission(string? code) =>
        code == "engine_operation.busy" || EngineJobExecutor.IsTransientAdmission(code);

    private bool RetryableRefusal(StepResult result) => result == StepResult.Refused &&
        (RetryableAdmission(refusedCode) || refusedCode == "cassandra_insufficient_memory");

    private bool SourceDown(StepResult result) => result == StepResult.Refused && refusedCode == "engine_source.not_running";

    // The source container is stopped: check again after 1, then every 5 minutes (a cheap agent inspection) instead of
    // failing for good. The wait does not expire; the chain is renewed at most ~5 minutes after the source runs again.
    private Task<EngineInitialProtectionView> WaitForSource(Guid jobId, string? previousResult) =>
        Defer(jobId, "protection_waiting_for_source", "engine_source.not_running",
            schemaWaitAttempt: Math.Min((PhaseOf(previousResult) == "protection_waiting_for_source" ? SchemaWaitAttempt(previousResult) : 0) + 1, 2));

    private static bool WaitingPhase(string engine, string? phase) =>
        phase == "protection_waiting_for_source" || engine == "cassandra" && phase == "protection_waiting_for_schema";

    private async Task<EngineInitialProtectionView> Defer(Guid jobId, string phase, string code, string? renewalPayload = null, int schemaWaitAttempt = 0,
        Guid? snapshotId = null, bool snapshotVerified = false)
    {
        // Waiting for tables: 1, 2, then every 5 minutes (a short-lived runtime check), so a keyspace that gets its first
        // table starts protection within ~5 minutes. Waiting for the source container: 1, then every 5 minutes.
        var backoff = phase == "protection_waiting_for_source" ? new[] { 1, 5 } : new[] { 1, 2, 5 };
        // Memory refusals clear slowly (other operations must finish): retry every 5 minutes, not every minute.
        var delayMinutes = schemaWaitAttempt > 0 ? backoff[Math.Min(schemaWaitAttempt, backoff.Length) - 1]
            : code == "cassandra_insufficient_memory" ? 5 : 1;
        var retryAtUtc = DateTime.UtcNow.AddMinutes(delayMinutes);
        var json = JsonSerializer.Serialize(new { phase, code, operationId = (Guid?)null, schemaWaitAttempt,
            retryAtUtc, snapshotId, snapshotVerified, productionReady = false, protectedDatabase = false });
        // BackgroundJobService persists Pending after this execution returns. The recurring reconciler dispatches it.
        if (renewalPayload is null)
            await context.JobExecutions.Where(j => j.Id == jobId).ExecuteUpdateAsync(setters => setters
                .SetProperty(j => j.ResultJson, json).SetProperty(j => j.ErrorMessage, code));
        else
            await context.JobExecutions.Where(j => j.Id == jobId && j.Status == JobStatus.Running)
                .ExecuteUpdateAsync(setters => setters.SetProperty(j => j.Status, JobStatus.Pending)
                    .SetProperty(j => j.ResultJson, json).SetProperty(j => j.ErrorMessage, code)
                    .SetProperty(j => j.PayloadJson, renewalPayload).SetProperty(j => j.FinishedAt, (DateTime?)null));
        return new(jobId, phase, code) { Deferred = true, ResultJson = json, Completed = false, NextAttemptAtUtc = retryAtUtc };
    }

    private static (Guid? SnapshotId, bool Verified) ReadAdmissionCheckpoint(string? json, string phase)
    {
        if (PhaseOf(json) != phase || json is null) return default;
        using var document = JsonDocument.Parse(json);
        var result = document.RootElement;
        return result.TryGetProperty("snapshotId", out var id) && id.ValueKind == JsonValueKind.String && id.TryGetGuid(out var snapshotId)
            ? ((Guid?)snapshotId, result.TryGetProperty("snapshotVerified", out var verified) && verified.ValueKind == JsonValueKind.True)
            : default;
    }

    private static int SchemaWaitAttempt(string? json)
    {
        if (json is null) return 0;
        using var document = JsonDocument.Parse(json);
        return document.RootElement.TryGetProperty("schemaWaitAttempt", out var n) && n.TryGetInt32(out var value) ? Math.Clamp(value, 0, 4) : 0;
    }

    private static DateTime? NextAttempt(string? json)
    {
        if (json is null) return null;
        using var document = JsonDocument.Parse(json);
        return document.RootElement.TryGetProperty("retryAtUtc", out var at) && at.TryGetDateTime(out var value) ? value : null;
    }

    private static bool RetryDue(string? json)
    {
        if (json is null) return true;
        using var document = JsonDocument.Parse(json);
        return !document.RootElement.TryGetProperty("retryAtUtc", out var at) || at.GetDateTime() <= DateTime.UtcNow;
    }

    private async Task<ServerAgentExecutionTarget?> SourceTarget(EngineSource source, CancellationToken ct)
    {
        var host = await context.EngineHosts.AsNoTracking().SingleAsync(h => h.Id == source.HostId && h.CompanyId == source.CompanyId, ct);
        if (host.ServerAgentBindingId is { } bindingId)
        {
            var binding = await context.ServerAgentBindings.AsNoTracking().SingleAsync(b => b.Id == bindingId &&
                b.CompanyId == source.CompanyId && b.ServerId == host.ServerId && b.IsActive && b.State == "active", ct);
            return new(source.CompanyId, binding.ServerId, binding.Id, binding.AgentInstanceId, binding.Revision);
        }
        if (host.ServerId is { } serverId && await context.ServerAgentBindings.AsNoTracking()
            .AnyAsync(b => b.CompanyId == source.CompanyId && b.ServerId == serverId && b.IsActive, ct))
            throw new InvalidOperationException("engine_source.host_binding_reconciliation_required");
        return null;
    }

    [Hangfire.AutomaticRetry(Attempts = 0)]
    [Hangfire.DisableConcurrentExecution(300)]
    // Binlog chain failures a new base (snapshot -> verify -> collection) resolves: DDL after the base (MariaDB logs DDL
    // as a non-transactional group), a lost stream (source restart) or purged/rotated-away binlogs.
    private static bool RenewMySqlChain(string? code) => code is "ddl_or_statement_unsupported" or "nontransactional_group" or
        "native_stream_disconnected" or "binlog_gap_or_purged" or "source_identity_changed" or
        // Connection to the source lost (stopped, restarted or unreachable): renew the base once it runs again.
        "sql_error_2002" or "sql_error_2003" or "sql_error_2006" or "sql_error_2013" or "sql_session_failed" or
        // The collector container died without a final record (host reboot, removal).
        "collector_not_running";

    // Oplog chain failures a new base resolves: rolled-over/rolled-back oplog, a lost source, or a multi-document
    // transaction the replay does not split (the next base starts after it).
    private static bool RenewMongoChain(string? code) => code is "oplog_rolled_over" or "oplog_gap" or "source_timeline_changed" or
        "transactions_not_supported" or "collection_failed" or "collector_not_running";

    public async Task ReconcileCassandraCollections(CancellationToken ct)
    {
        var engines = new[] { "cassandra", "mysql", "mariadb", "mongodb" }.Where(FlagsReady).ToArray();
        if (engines.Length == 0) return;
        // Source identity is still in legacy text payloads. Join the actual source and filter its engine,
        // never infer engine from a substring. Bound the batch and rotate by last poll to avoid starvation.
        var batch = await (from job in context.JobExecutions.AsNoTracking()
            join source in context.EngineSources.AsNoTracking() on job.CompanyId equals source.CompanyId
            where engines.Contains(source.Engine) && source.IsActive && source.State == "active" &&
                job.Type == "engine_initial_protection" && job.Status == JobStatus.Completed && job.PayloadJson != null &&
                (job.PayloadJson.Contains("\"sourceId\":\"" + source.Id.ToString() + "\"") ||
                 job.PayloadJson.Contains("\"SourceId\":\"" + source.Id.ToString() + "\"")) && job.ResultJson != null &&
                (job.ResultJson.Contains("\"phase\":\"protection_collection_started\"") ||
                 job.ResultJson.Contains("\"phase\":\"protection_chain_rebuilding\""))
            orderby job.UpdatedAt ?? job.CreatedAt, job.Id
            select new { Job = job, Source = source }).Take(20).ToListAsync(ct);
        foreach (var entry in batch)
        {
            var job = entry.Job;
            var source = entry.Source;
            await context.JobExecutions.Where(j => j.Id == job.Id && j.Status == JobStatus.Completed)
                .ExecuteUpdateAsync(setters => setters.SetProperty(j => j.UpdatedAt, (DateTime?)DateTime.UtcNow), ct);
            var payload = JsonSerializer.Deserialize<Payload>(job.PayloadJson!, PayloadJson);
            if (payload is not { Consent: true } || payload.Engine != source.Engine || payload.SourceId != source.Id || payload.DatabaseId != source.DatabaseInstanceId) continue;
            var engine = source.Engine;
            using var result = JsonDocument.Parse(job.ResultJson!);
            if (!result.RootElement.TryGetProperty("operationId", out var id) || !id.TryGetGuid(out var collectionId)) continue;
            try
            {
                var target = await SourceTarget(source, ct);
                JsonElement statusParameters;
                if (engine == "cassandra") statusParameters = JsonSerializer.SerializeToElement(new { collectionId });
                else
                {
                    // The binlog chain is bound to its base snapshot: pass the native snapshot id of the collector.
                    var nativeSnapshot = await (from actor in context.EngineActors.AsNoTracking()
                        join snap in context.EngineSnapshots.AsNoTracking() on actor.SnapshotId equals snap.Id
                        where actor.CompanyId == job.CompanyId && actor.ActorId == collectionId && actor.SourceId == source.Id
                        select (Guid?)snap.SnapshotId).FirstOrDefaultAsync(ct);
                    if (nativeSnapshot is null) continue;
                    statusParameters = JsonSerializer.SerializeToElement(new { collectionId, snapshotId = nativeSnapshot });
                }
                var status = await runner.ExecuteAsync(engine, "collection-status",
                    new(job.CompanyId, Guid.NewGuid(), statusParameters) { Target = target }, ct);
                if (status.StatusCode != 200 || status.Result.State is "running" or "collecting") continue;
                // A chain stopped cleanly by the operator (actor recorded as stopped) closes the job. A clean stop the operator
                // never asked for (host reboot or container shutdown sends SIGTERM) must renew protection like a lost stream.
                var unexpectedStop = status.Result.State == "stopped" &&
                    await context.EngineActors.AsNoTracking().AnyAsync(a => a.CompanyId == job.CompanyId && a.SourceId == source.Id &&
                        a.ActorId == collectionId && a.State != "stopped" && a.State != "removed", ct);
                if (status.Result.State == "stopped" && !unexpectedStop)
                {
                    await Finish(job.Id, true, "protection_base_verified", "Coleta encerrada. Nenhuma nova cadeia foi iniciada automaticamente.");
                    continue;
                }
                var code = unexpectedStop ? "collector_stopped_unexpectedly" : status.Result.Details.GetProperty("code").GetString();
                // A failed Cassandra stop requested by an operator is already persisted as a failed actor.
                var renewCassandraFailure = engine == "cassandra" && status.Result.State == "failed" &&
                    CassandraOperationErrors.RenewChain(code) &&
                    await context.EngineActors.AsNoTracking().AnyAsync(a => a.CompanyId == job.CompanyId && a.SourceId == source.Id &&
                        a.ActorId == collectionId && (a.State == "running" || a.State == "collecting"), ct);
                var rebuilding = JsonSerializer.Serialize(new { phase = "protection_chain_rebuilding", code, operationId = collectionId,
                    productionReady = false, protectedDatabase = false });
                if (await context.JobExecutions.Where(j => j.Id == job.Id && j.Status == JobStatus.Completed && j.ResultJson == job.ResultJson)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(j => j.ResultJson, rebuilding)
                        .SetProperty(j => j.Status, JobStatus.Running).SetProperty(j => j.StartedAt, (DateTime?)DateTime.UtcNow)
                        .SetProperty(j => j.FinishedAt, (DateTime?)null), ct) != 1) continue;
                var stopped = await RunStep(new(job.CompanyId, payload.UserId, source.Id, engine, "stop-log-collection",
                    JsonSerializer.SerializeToElement(new { collectionId }), null, false, Guid.NewGuid()), ct);
                // A binlog collector that already failed is refused by stop (collector_failed_stopped) after removal. Its own
                // terminal 'failed' index record proves it no longer collects: confirm it again before renewing.
                // The same proof holds for a chain stopped by a host reboot whose collector container is gone or exited non-zero.
                if (stopped != StepResult.Completed && engine != "cassandra" && (status.Result.State == "failed" || unexpectedStop))
                {
                    var again = await runner.ExecuteAsync(engine, "collection-status",
                        new(job.CompanyId, Guid.NewGuid(), statusParameters) { Target = target }, ct);
                    if (again.StatusCode == 200 && again.Result.State == status.Result.State)
                    {
                        // Record the proven terminal state so admission and renewal see no active collector.
                        await context.EngineArtifactLeases.Where(l => l.CompanyId == job.CompanyId && l.ActorId == collectionId && l.ReleasedAtUtc == null)
                            .ExecuteUpdateAsync(x => x.SetProperty(l => l.ReleasedAtUtc, (DateTime?)DateTime.UtcNow), ct);
                        await context.EngineActors.Where(a => a.CompanyId == job.CompanyId && a.SourceId == source.Id && a.ActorId == collectionId)
                            .ExecuteUpdateAsync(x => x.SetProperty(a => a.State, status.Result.State).SetProperty(a => a.LastSeenAtUtc, DateTime.UtcNow), ct);
                        stopped = StepResult.Completed;
                    }
                }
                if (stopped != StepResult.Completed)
                {
                    await Finish(job.Id, false, "protection_reconciliation_required", UncertainMessage);
                    continue;
                }
                if (unexpectedStop || status.Result.State == "failed" && (engine == "cassandra" ? renewCassandraFailure
                        : engine == "mongodb" ? RenewMongoChain(code) : RenewMySqlChain(code)))
                {
                    // Requeue atomically after proven stop; no completed job can lose its collection reference between writes.
                    var json = JsonSerializer.Serialize(payload with { ExpiresAtUtc = DateTime.UtcNow.AddHours(24) }, PayloadJson);
                    await Defer(job.Id, "protection_chain_rebuilding", code!, json);
                }
                else if (status.Result.State == "failed")
                    await Finish(job.Id, false, "protection_incomplete", code ?? "collection_failed");
                else
                    await Finish(job.Id, true, "protection_base_verified", "Coleta encerrada. Nenhuma nova cadeia foi iniciada automaticamente.");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch
            {
                // Before the claim, a status outage can be inspected again. After the claim, preserve the
                // Running phase: a crash/uncertain stop is reconciled as stale, never blindly recaptured.
            }
        }
    }

    private async Task SavePhase(Guid jobId, string phase, Guid? operationId)
    {
        var json = Result(phase, operationId);
        await context.JobExecutions.Where(job => job.Id == jobId && job.Status == JobStatus.Running)
            .ExecuteUpdateAsync(setters => setters.SetProperty(job => job.ResultJson, json));
    }

    private async Task<EngineInitialProtectionView> Finish(Guid jobId, bool completed, string phase, string message, Guid? operationId = null)
    {
        var status = completed ? JobStatus.Completed : phase == "protection_reconciliation_required" ? JobStatus.DeadLetter : JobStatus.Failed;
        var json = Result(phase, operationId);
        await context.JobExecutions.Where(job => job.Id == jobId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(job => job.Status, status)
                .SetProperty(job => job.ResultJson, json)
                .SetProperty(job => job.ErrorMessage, completed ? null : message)
                .SetProperty(job => job.FinishedAt, (DateTime?)DateTime.UtcNow));
        // Persisted verbatim by BackgroundJobService: keep the stable code/source text; readers localize per request.
        return new(jobId, phase, completed ? null : message)
        {
            ResultJson = json,
            Completed = completed
        };
    }

    public const string RestoreFailedMessage = "A restauração falhou e o destino foi preservado como evidência. Nenhuma proteção foi iniciada; o banco não está protegido.";

    private static string LocalizeProtectionMessage(string message) => message switch
    {
        RestoreFailedMessage => LocalizedText.Select(message,
            "The restore failed and the destination was preserved as evidence. No protection was started; the database is not protected."),
        "Restauração de ensaio verificada neste laboratório. A licença não autoriza coleta contínua de logs. Não trate como pronto para produção. Isso não é proteção de produção." => LocalizedText.Select(message,
            "Trial restore verified in this lab. The license does not authorize continuous log collection. Do not treat as production-ready. This is not production protection."),
        "A restauração de ensaio foi verificada, mas a coleta contínua não foi admitida. Não repita a captura. Não trate como pronto para produção." => LocalizedText.Select(message,
            "The trial restore was verified, but continuous collection was not admitted. Do not repeat the capture. Do not treat as production-ready."),
        "Restauração de ensaio verificada e coleta contínua iniciada. Início da coleta não comprova cobertura nem produção. Não trate como pronto para produção." => LocalizedText.Select(message,
            "Trial restore verified and continuous collection started. Starting collection does not prove coverage or production readiness. Do not treat as production-ready."),
        "A proteção inicial expirou antes do despacho. O banco foi preservado e nenhuma captura nova será repetida automaticamente." => LocalizedText.Select(message,
            "Initial protection expired before dispatch. The database was preserved and no new capture will be repeated automatically."),
        "Banco criado sem autorização de I/O e locks da proteção inicial. Nenhuma captura foi despachada. O banco não está protegido." => LocalizedText.Select(message,
            "Database created without authorization for initial protection I/O and locks. No capture was dispatched. The database is not protected."),
        "Banco preservado. A versão ou o perfil não admite a proteção automática desta publicação. O banco não foi marcado como protegido." => LocalizedText.Select(message,
            "Database preserved. The version or profile does not admit automatic protection in this publication. The database was not marked as protected."),
        "Banco preservado. A proteção inicial está bloqueada pela configuração da instalação. Nenhuma captura foi despachada." => LocalizedText.Select(message,
            "Database preserved. Initial protection is blocked by the installation configuration. No capture was dispatched."),
        "Banco preservado. As imagens ou capacidades do agente não puderam ser confirmadas. Nenhuma captura foi despachada." => LocalizedText.Select(message,
            "Database preserved. The agent images or capabilities could not be confirmed. No capture was dispatched."),
        "Banco preservado. A imagem da versão suportada não está disponível no agente. Nenhuma captura foi despachada." => LocalizedText.Select(message,
            "Database preserved. The image for the supported version is not available on the agent. No capture was dispatched."),
        "Banco preservado. A origem registrada não está ativa para proteção inicial. Nenhuma captura foi despachada." => LocalizedText.Select(message,
            "Database preserved. The registered source is not active for initial protection. No capture was dispatched."),
        "Banco preservado. O keyspace registrado não foi encontrado. Nenhuma captura foi despachada." => LocalizedText.Select(message,
            "Database preserved. The registered keyspace was not found. No capture was dispatched."),
        "Banco preservado. A captura inicial não foi admitida. Nenhuma repetição automática será feita." => LocalizedText.Select(message,
            "Database preserved. The initial capture was not admitted. No automatic retry will be made."),
        "A captura foi catalogada, mas a verificação de restauração não foi admitida. Não repita a captura. O banco foi preservado. Não trate como pronto para produção." => LocalizedText.Select(message,
            "The capture was catalogued, but restore verification was not admitted. Do not repeat the capture. The database was preserved. Do not treat as production-ready."),
        "A proteção inicial ficou incerta. Não repita a operação. Preserve o banco, os volumes e o job, e inspecione antes de qualquer nova captura." => LocalizedText.Select(message,
            "Initial protection is uncertain. Do not repeat the operation. Preserve the database, volumes and job, and inspect before any new capture."),
        "Coleta encerrada. Nenhuma nova cadeia foi iniciada automaticamente." => LocalizedText.Select(message,
            "Collection stopped. No new chain was started automatically."),
        "engine_source.not_running" => LocalizedText.Select("O container do banco está parado. A proteção será retomada quando ele voltar a rodar.",
            "The database container is stopped. Protection resumes once it runs again."),
        "mongo_backup_path_not_writable" => LocalizedText.Select("O runtime MongoDB não conseguiu gravar na pasta de backups (/backups). Verifique as permissões do volume de backups e tente novamente.",
            "The MongoDB runtime could not write to the backup directory (/backups). Check the backup volume permissions and try again."),
        "mongo_snapshot.reconciled_absent" => LocalizedText.Select("O snapshot anterior do MongoDB falhou sem gerar artefatos no volume de backups e foi reconciliado. Você pode executar a proteção novamente.",
            "The previous MongoDB snapshot failed without producing artifacts in the backup volume and was reconciled. You can run protection again."),
        _ => message
    };

    private bool FlagsReady(string engine)
    {
        var multi = string.Equals(configuration["MULTI_ENGINE_OPERATIONS_ENABLED"], "true", StringComparison.OrdinalIgnoreCase);
        var physical = string.Equals(configuration["PHYSICAL_SNAPSHOTS_ENABLED"], "true", StringComparison.OrdinalIgnoreCase);
        return multi && (engine is "mongodb" or "cassandra" || physical);
    }

    private static bool Supported(string engine, string? version) => engine switch
    {
        "mysql" => version?.StartsWith("8.4.", StringComparison.Ordinal) == true,
        "mariadb" => version?.StartsWith("11.4.13-MariaDB", StringComparison.Ordinal) == true,
        "mongodb" => version?.StartsWith("8.0.", StringComparison.Ordinal) == true || version?.StartsWith("8.2.", StringComparison.Ordinal) == true,
        "cassandra" => version?.StartsWith("5.0.", StringComparison.Ordinal) == true,
        _ => false
    };

    // The remote agent already provisioned this exact version; Supported() still gates the profile.
    private static IReadOnlyDictionary<string, EngineProvisioningCapability> RemoteCapabilities(string engine, string? version) =>
        new Dictionary<string, EngineProvisioningCapability> { [engine] = new(Versions: ["8.4", "11.4", "8.0", "8.2", "5.0"]) };

    private static bool ImageReady(IReadOnlyDictionary<string, EngineProvisioningCapability> capabilities, string engine, string? version)
    {
        if (!Supported(engine, version) || !capabilities.TryGetValue(engine, out var capability) || capability.Versions is not { Length: > 0 } versions)
            return false;
        var family = engine switch
        {
            "mysql" => "8.4",
            "mariadb" => "11.4",
            "mongodb" => version!.StartsWith("8.2.", StringComparison.Ordinal) ? "8.2" : "8.0",
            "cassandra" => "5.0",
            _ => ""
        };
        return versions.Contains(family, StringComparer.Ordinal);
    }

    // Both casings are accepted so jobs written by earlier publications stay discoverable.
    private static bool Matches(Guid databaseId, string? payloadJson) =>
        payloadJson != null && (payloadJson.Contains($"\"databaseId\":\"{databaseId:D}\"", StringComparison.Ordinal)
            || payloadJson.Contains($"\"DatabaseId\":\"{databaseId:D}\"", StringComparison.Ordinal));
    private static string Result(string phase, Guid? operationId) => JsonSerializer.Serialize(new { phase, operationId, productionReady = false, protectedDatabase = false });
    private static string? PhaseOf(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty("phase", out var phase) && phase.ValueKind == JsonValueKind.String ? phase.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    private const string UncertainMessage = "A proteção inicial ficou incerta. Não repita a operação. Preserve o banco, os volumes e o job, e inspecione antes de qualquer nova captura.";
    private string? refusedCode;
    private enum StepResult { Completed, AdmissionFailed, Uncertain, WaitingForSchema, Refused }
}
