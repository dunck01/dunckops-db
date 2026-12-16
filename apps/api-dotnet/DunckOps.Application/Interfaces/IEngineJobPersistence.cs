using System.Text.Json;

namespace DunckOps.Application.Interfaces;

public sealed record EngineJobSubmission(Guid CompanyId, Guid UserId, Guid SourceId,
    string Engine, string Operation, JsonElement Parameters, Guid? StorageConfigId, bool PublishRemote, Guid? JobId = null)
{
    public override string ToString() => nameof(EngineJobSubmission);
}

public sealed record EngineJobView(Guid JobId, Guid OperationId, Guid SourceId, string Engine,
    string Operation, string State, DateTime CreatedAt, DateTime? FinishedAt)
{
    public Guid? TargetSourceId { get; init; }
    public DateTime? NativeDispatchedAtUtc { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Code { get; init; }
}

public sealed record EngineJobClaim(Guid JobId, Guid OperationId, Guid CompanyId, Guid UserId,
    Guid SourceId, string Engine, string Operation, Guid ClaimId, DateTime ExpiresAtUtc,
    string EncryptedParameters, Guid? StorageConfigId, bool PublishRemote)
{
    public Guid? ServerId { get; init; }
    public Guid? ServerAgentBindingId { get; init; }
    public Guid? AgentInstanceId { get; init; }
    public long? BindingRevision { get; init; }

    public ServerAgentExecutionTarget? ToExecutionTarget()
        => ServerId is { } serverId && ServerAgentBindingId is { } bindingId && AgentInstanceId is { } agentInstanceId
            ? new ServerAgentExecutionTarget(CompanyId, serverId, bindingId, agentInstanceId, BindingRevision)
            : null;

    public override string ToString() => nameof(EngineJobClaim);
}

/// <summary>Admission, source binding and reservation shared by enqueue and dispatch.</summary>
public interface IEngineJobAdmission
{
    Task ValidateAsync(EngineJobSubmission submission, CancellationToken cancellationToken);
    Task ValidateDispatchAsync(EngineJobClaim claim, JsonElement parameters, CancellationToken cancellationToken);
}

/// <summary>All transitions must be conditional on persisted phase and claim ownership.</summary>
public interface IEngineJobPersistence
{
    // Commit JobExecution, execution, references and reservations atomically before scheduling Hangfire.
    Task<EngineJobView> CreateAsync(EngineJobSubmission submission, CancellationToken cancellationToken);
    Task<EngineJobView?> GetAsync(Guid companyId, Guid jobId, CancellationToken cancellationToken);
    Task<IReadOnlyList<EngineJobView>> ListAsync(Guid companyId, int limit, CancellationToken cancellationToken);
    Task<bool> CancelQueuedAsync(Guid companyId, Guid jobId, CancellationToken cancellationToken);
    Task<bool> RequestPublicationAsync(Guid companyId, Guid jobId, CancellationToken cancellationToken);
    Task<EngineJobClaim?> ClaimNativeAsync(Guid jobId, CancellationToken cancellationToken);
    // Commit before any external effect. False means ownership lost: never call native runner.
    Task<bool> MarkNativeDispatchedAsync(EngineJobClaim claim, CancellationToken cancellationToken);
    // Preserve trusted proof privately, clear credentials and commit native_completed atomically.
    Task SaveNativeCompletionAsync(EngineJobClaim claim, EngineOperationResponse response,
        PhysicalSnapshotResult? snapshot, CancellationToken cancellationToken);
    Task SaveRecoveryCompletionAsync(EngineJobClaim claim, CancellationToken cancellationToken);
    // Unknown preserves reservations and leases; both terminal transitions clear credentials.
    Task FinishNativeAsync(EngineJobClaim claim, bool completionUnknown, string errorCode,
        CancellationToken cancellationToken, Guid? failedCollectorId = null);
    // Capture/inspect native artifacts and publish stable replicas without re-executing native work.
    // Distributed publication claim and expiry must protect this entire operation.
    Task PublishNativeCompletionAsync(Guid jobId, CancellationToken cancellationToken);
    // Only expired owners may be reconciled; dispatched native work must never become queued.
    Task ReconcileExpiredClaimsAsync(CancellationToken cancellationToken);
    Task DispatchQueuedAsync(CancellationToken cancellationToken);
    // Restore verifications dispatched before this worker started died with the previous worker: settle them as failed.
    Task<int> FailInterruptedVerificationsAsync(DateTime workerStartedAtUtc, CancellationToken cancellationToken) => Task.FromResult(0);
    Task ReconcileAbsentMySqlTargetAsync(Guid companyId, Guid targetSourceId, string engine, CancellationToken ct)
        => Task.FromException(new NotSupportedException("MySQL-family target reconciliation unavailable."));
    Task ReconcileAbsentMongoSnapshotsAsync(Guid? companyId, Guid? sourceId, CancellationToken ct) => Task.CompletedTask;
    Task ReserveOperationLeaseAsync(Guid companyId, Guid sourceId, Guid operationId, string engine, Guid snapshotId, CancellationToken ct);
    Task ReleaseOperationLeaseAsync(Guid companyId, Guid operationId, CancellationToken ct);
    Task ReserveCollectorAsync(Guid companyId, Guid sourceId, Guid actorId, string engine, Guid snapshotId, CancellationToken ct);
    Task ConfirmCollectorAsync(Guid companyId, Guid sourceId, Guid actorId, string engine, EngineOperationResponse? response, CancellationToken ct);
}

public interface IEngineCatalogService
{
    Task<EngineJobView> EnqueueRecoveryAsync(Guid companyId, Guid userId, Guid snapshotId, Guid replicaId, CancellationToken ct);
    Task<Guid> ImportAsync(Guid companyId, Guid userId, Guid sourceId, Guid nativeSnapshotId, CancellationToken ct);
    Task CaptureAsync(Guid executionId, CancellationToken ct);
    Task PublishAsync(Guid executionId, CancellationToken ct);
    Task RecoverForExecutionAsync(EngineJobClaim claim, CancellationToken ct);
    Task EnsureSourceDeletableAsync(Guid companyId, Guid userId, IReadOnlyCollection<Guid> databaseIds, CancellationToken ct);
    Task<List<Guid>> PrepareSourceDeletionAsync(Guid companyId, Guid userId, IReadOnlyCollection<Guid> databaseIds, bool deactivate, CancellationToken ct);
    Task DeleteSourceArtifactsAsync(Guid companyId, Guid userId, Guid sourceId, CancellationToken ct);
    Task ApplyRetentionAsync(CancellationToken ct);
}

public interface IEngineJobQueue
{
    string Enqueue(Guid jobId, string queue);
}
