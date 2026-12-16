using DunckOps.Application.Common.Helpers;
using System.Text.Json;
using System.Text.RegularExpressions;
using DunckOps.Application.Interfaces;
using Hangfire;
using Hangfire.States;
using Microsoft.Extensions.Logging;

namespace DunckOps.Infrastructure.Services;

public sealed class EngineJobQueue(IBackgroundJobClient client) : IEngineJobQueue
{
    public string Enqueue(Guid jobId, string queue)
    {
        if (jobId == Guid.Empty || queue is not ("backup" or "restore" or "replication"))
            throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Job ou fila inválidos.", "Invalid job or queue."));
        return client.Create<EngineJobExecutor>(executor => executor.ExecuteAsync(jobId, CancellationToken.None),
            new EnqueuedState(queue));
    }
}

public sealed class EngineJobExecutor(IEngineJobPersistence persistence, IEngineJobAdmission admission,
    IEncryptionService encryption, IEngineOperationRunner runner, IPhysicalSnapshotRunner snapshots, IEngineCatalogService catalog,
    ILogger<EngineJobExecutor> logger)
{
    [AutomaticRetry(Attempts = 0)]
    public async Task ExecuteAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var claim = await persistence.ClaimNativeAsync(jobId, cancellationToken);
        if (claim == null)
        {
            await persistence.PublishNativeCompletionAsync(jobId, cancellationToken);
            return;
        }

        var dispatched = false;
        var nativeCompleted = false;
        try
        {
            if (claim.ExpiresAtUtc <= DateTime.UtcNow)
            {
                await persistence.FinishNativeAsync(claim, false, "engine_job.credentials_expired", CancellationToken.None);
                return;
            }
            using var document = JsonDocument.Parse(encryption.Decrypt(claim.EncryptedParameters),
                new JsonDocumentOptions { MaxDepth = 32 });
            var parameters = document.RootElement;
            await admission.ValidateDispatchAsync(claim, parameters, cancellationToken);
            await catalog.RecoverForExecutionAsync(claim, cancellationToken);
            if (claim.Operation == "recover-local")
            {
                await persistence.SaveRecoveryCompletionAsync(claim, cancellationToken);
                nativeCompleted = true;
            }
            else
            {
            if (!await persistence.MarkNativeDispatchedAsync(claim, cancellationToken)) return;
            dispatched = true;
            var target = claim.ToExecutionTarget();

            EngineOperationResponse response;
            PhysicalSnapshotResult? physical = null;
            if (claim.Operation == "physical-snapshot")
            {
                try
                {
                physical = await snapshots.PrepareAsync(new PhysicalSnapshotAgentRequest
                {
                    CompanyId = claim.CompanyId,
                    SnapshotId = claim.OperationId,
                    Engine = claim.Engine,
                    SourceContainer = parameters.GetProperty("sourceContainer").GetString()!,
                    Username = parameters.GetProperty("username").GetString()!,
                    Password = parameters.GetProperty("password").GetString()!,
                    AllowBriefLocks = parameters.GetProperty("allowBriefLocks").GetBoolean(),
                    Target = target
                }, cancellationToken);
                }
                catch (DunckOps.Application.Common.Exceptions.ConflictException busy) when (busy.Code == "physical_snapshot.busy")
                {
                    // The agent runs one physical snapshot at a time and refuses others (409) before any effect:
                    // a definitive busy refusal, deferred by the caller like engine_operation.busy, never uncertain.
                    await persistence.FinishNativeAsync(claim, false, "engine_operation.busy", CancellationToken.None);
                    return;
                }
                if (physical.SnapshotId != claim.OperationId || physical.Engine != claim.Engine)
                    throw new InvalidOperationException("engine_job.native_identity_mismatch");
                response = new(200, new(claim.OperationId, claim.Engine, claim.Operation, physical.State,
                    JsonSerializer.SerializeToElement(new { snapshotId = physical.SnapshotId })));
            }
            else
            {
                response = await runner.ExecuteAsync(claim.Engine, claim.Operation,
                    new(claim.CompanyId, claim.OperationId, parameters) { Target = target }, cancellationToken);
            }
            if (response.Result.OperationId != claim.OperationId || response.Result.Engine != claim.Engine ||
                response.Result.Operation != claim.Operation)
                throw new InvalidOperationException("engine_job.native_identity_mismatch");
            // Non-success can follow an external effect. Keep reservations until reconciliation.
            if (response.StatusCode is < 200 or >= 300 || !NativeSuccess(claim, response.Result.State))
            {
                var failedCollector = claim.Engine is "mysql" or "mariadb" or "mongodb" && claim.Operation == "stop-log-collection" &&
                    response.Result.Details.TryGetProperty("code", out var stopDetail) && stopDetail.ValueKind == JsonValueKind.String &&
                    stopDetail.GetString() == "collector_failed_stopped";
                var busy = claim.Engine is "mysql" or "mariadb" or "mongodb" && response.StatusCode == 409 &&
                    response.Result.Details.TryGetProperty("code", out var busyCode) && busyCode.ValueKind == JsonValueKind.String &&
                    busyCode.GetString() == "engine_operation.busy";
                var mongoCode = claim.Engine == "mongodb" && response.Result.Details.TryGetProperty("code", out var mongoDetail) &&
                    mongoDetail.ValueKind == JsonValueKind.String && mongoDetail.GetString() is "mongo_backup_path_not_writable" or "mongo_operation_failed"
                    ? mongoDetail.GetString() : null;
                var code = busy ? "engine_operation.busy" : failedCollector ? "collector_failed_stopped"
                    : mongoCode != null ? mongoCode
                    : claim.Engine == "cassandra" && response.Result.Details.TryGetProperty("code", out var detail) &&
                    detail.ValueKind == JsonValueKind.String && CassandraOperationErrors.Known(detail.GetString())
                    ? detail.GetString()! : "engine_job.native_completion_unverified";
                Guid? collector = failedCollector && parameters.TryGetProperty("collectionId", out var stopped) && stopped.TryGetGuid(out var stoppedId) ? stoppedId : null;
                await persistence.FinishNativeAsync(claim,
                    !(busy || failedCollector || claim.Engine == "cassandra" && CassandraOperationErrors.DefinitiveRefusal(claim.Operation, code)),
                    code, CancellationToken.None, collector);
                return;
            }
            await persistence.SaveNativeCompletionAsync(claim, response, physical, CancellationToken.None);
            nativeCompleted = true;
            }
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Native engine job {JobId} failed (dispatched: {Dispatched})", jobId, dispatched);
            if (!nativeCompleted)
                await persistence.FinishNativeAsync(claim, dispatched,
                    dispatched ? exception is DunckOps.Application.Common.Exceptions.ServiceUnavailableException { Code: "physical_snapshot.runtime_failed" }
                        ? "physical_snapshot.runtime_failed" : "engine_job.native_completion_unknown"
                        : SafeFailureCode(exception), CancellationToken.None);
            throw new InvalidOperationException(dispatched
                ? "engine_job.native_completion_unknown" : "engine_job.admission_failed");
        }

        // Publication errors leave native_completed/publishing intact. Never replay native work.
        await persistence.PublishNativeCompletionAsync(jobId, cancellationToken);
    }

    [AutomaticRetry(Attempts = 0)]
    public Task ReconcileAsync(CancellationToken cancellationToken) =>
        persistence.ReconcileExpiredClaimsAsync(cancellationToken);

    [AutomaticRetry(Attempts = 0)]
    public Task ApplyRetentionAsync(CancellationToken cancellationToken) =>
        catalog.ApplyRetentionAsync(cancellationToken);

    private static bool NativeSuccess(EngineJobClaim claim, string state) => (claim.Engine, claim.Operation) switch
    {
        ("mysql" or "mariadb", "physical-snapshot") => state == "prepared",
        ("mysql" or "mariadb", "restore" or "verify-restore" or "restore-pitr") => state == "validated",
        ("mysql" or "mariadb", "configure-standby") => state == "standby",
        ("mysql" or "mariadb", "promote-standby") => state == "promoted",
        ("mysql" or "mariadb", "start-log-collection") => state == "collecting",
        ("mysql" or "mariadb" or "mongodb", "stop-log-collection") => state == "stopped",
        ("mongodb" or "cassandra", "start-log-collection") => state == "running",
        ("mongodb", "snapshot" or "verify-restore" or "restore-pitr" or "configure-standby") => state == "completed",
        ("cassandra", "snapshot") => state is "completed" or "waiting-for-schema",
        ("cassandra", "stop-log-collection") => state is "stopped" or "failed",
        ("cassandra", "collection-status") => state is "running" or "stopped" or "failed",
        ("cassandra", "verify-restore" or "restore-pitr") => state == "completed",
        _ => false
    };

    internal static bool IsTransientAdmission(string? code) => code is
        "engine_job.admission_httprequestexception" or "engine_job.admission_socketexception"
        or "engine_job.admission_taskcanceledexception" or "engine_job.admission_operationcanceledexception"
        or "engine_job.admission_timeoutexception";

    internal static string SafeFailureCode(Exception exception)
    {
        var candidate = exception switch
        {
            DunckOps.Application.Common.Exceptions.ForbiddenException forbidden =>
                forbidden.Code == "forbidden" ? "engine_job.admission_denied" : forbidden.Code,
            DunckOps.Domain.Exceptions.BusinessException business =>
                business.Code == "business.error" ? "engine_job.admission_rejected" : business.Code,
            ArgumentException => "engine_job.admission_invalid_parameters",
            InvalidOperationException invalid => IsSafeFailureCode(invalid.Message)
                ? invalid.Message : "engine_job.admission_invalid_operation",
            _ => "engine_job.admission_" + Regex.Replace(exception.GetType().Name,
                "[^A-Za-z0-9]+", "_").Trim('_').ToLowerInvariant()
        };
        return IsSafeFailureCode(candidate) ? candidate : "engine_job.admission_failed";
    }

    private static bool IsSafeFailureCode(string candidate) => Regex.IsMatch(candidate,
        "\\A(?:(?:engine_job|engine_operation|engine_source|server_agent|physical_snapshot|mysql|mariadb|mongodb|cassandra|operations)\\.[a-z0-9_.-]{1,112}|(?:physical_snapshots|multi_engine_operations)_[a-z0-9_-]{1,96})\\z",
        RegexOptions.CultureInvariant);
}
