namespace DunckOps.Domain.Entities;

public sealed class EngineHost : Entity
{
    public Guid CompanyId { get; set; }
    public string AgentId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public Guid? ServerId { get; set; }
    public Guid? ServerAgentBindingId { get; set; }
}
