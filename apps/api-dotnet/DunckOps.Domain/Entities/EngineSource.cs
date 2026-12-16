namespace DunckOps.Domain.Entities;

public sealed class EngineSource : Entity
{
    public Guid CompanyId { get; set; }
    public Guid ProjectId { get; set; }
    public Guid HostId { get; set; }
    public Guid? DatabaseInstanceId { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public Guid? ReservationOwnerExecutionId { get; set; }
    public string Engine { get; set; } = string.Empty;
    public string ContainerId { get; set; } = string.Empty;
    public string DatabaseName { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Scope { get; set; } = "instance";
    public Guid? StorageConfigId { get; set; }
    public Guid? CredentialSecretId { get; set; }
    public string State { get; set; } = "active";
    public bool IsRestoreTarget { get; set; }
    public Guid? OriginSourceId { get; set; }
}
