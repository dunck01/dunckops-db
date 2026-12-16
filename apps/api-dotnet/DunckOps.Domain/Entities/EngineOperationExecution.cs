using System.Text.Json.Serialization;

namespace DunckOps.Domain.Entities;

public sealed class EngineOperationExecution : Entity
{
    public Guid CompanyId { get; set; }
    public Guid ProjectId { get; set; }
    public Guid SourceId { get; set; }
    public Guid JobExecutionId { get; set; }
    public Guid UserId { get; set; }
    public Guid OperationId { get; set; }
    public string Engine { get; set; } = string.Empty;
    public string Operation { get; set; } = string.Empty;
    public string State { get; set; } = "queued";
    [JsonIgnore] public string? EncryptedParameters { get; set; }
    public DateTime? CredentialsExpireAtUtc { get; set; }
    public Guid? ClaimId { get; set; }
    public DateTime? ClaimExpiresAtUtc { get; set; }
    public bool PublishRemote { get; set; }
    public DateTime? NativeDispatchedAtUtc { get; set; }
    public DateTime? NativeCompletedAtUtc { get; set; }
    public string? ResultJson { get; set; }
    public string? ErrorCode { get; set; }
    public Guid? StorageConfigId { get; set; }
    public Guid? SnapshotId { get; set; }
    public string? HangfireId { get; set; }
    public bool CancellationRequested { get; set; }
    public Guid? TargetReservationSourceId { get; set; }
    public Guid? ServerId { get; set; }
    public Guid? ServerAgentBindingId { get; set; }
    public Guid? AgentInstanceId { get; set; }
    public long? BindingRevision { get; set; }
}
