using System.Text.Json.Serialization;

namespace DunckOps.Domain.Entities;

// Dedicated catalog resource. Never register it as a global-agent database.
public sealed class RemotePostgresProvision : Entity
{
    public Guid CompanyId { get; set; }
    public Guid ProjectId { get; set; }
    public Guid ServerId { get; set; }
    public Guid BindingId { get; set; }
    public Guid AgentInstanceId { get; set; }
    public long BindingRevision { get; set; }
    public Guid RequestedByUserId { get; set; }
    public string Name { get; set; } = "";
    public string Image { get; set; } = "";
    public string Major { get; set; } = "";
    [JsonIgnore] public string EncryptedPassword { get; set; } = "";
    public string State { get; set; } = "reserved";
    public long Revision { get; set; }
    public DateTime? DispatchedAtUtc { get; set; }
    public string? ContainerId { get; set; }
    public int? Port { get; set; }
    public DateTime? CataloguedAtUtc { get; set; }
    public Guid? CataloguedByUserId { get; set; }
}
