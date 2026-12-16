using System.Text.Json.Serialization;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Services;
using MediatR;

namespace DunckOps.Application.Commands.ControlPlane;

public sealed record ManageServerAgentWorkflowCommand(Guid CompanyId, Guid UserId, Guid ServerId, string Action,
    Guid? WorkflowId = null, string? PlanHash = null, string Kind = "configure", bool InstallDocker = false,
    bool DownloadImage = false, bool UseSavedSshAccess = false,
    [property: JsonIgnore] string? RootPrivateKey = null, [property: JsonIgnore] string? RootPassword = null)
    : IRequest<ServerAgentWorkflowOverview>, IAuditableCommand
{
    public string ActionName => "server.agent.workflow." + Action;
    public string EntityType => "ServerAgentWorkflow";
    public Guid? EntityId => WorkflowId;
    public object AuditMetadata => new { ServerId, WorkflowId, Action, Kind, InstallDocker, DownloadImage, UseSavedSshAccess };
    public object? AuditResultMetadata(object? response) => response is ServerAgentWorkflowOverview r
        ? new { State = r.Workflow?.State, Step = r.Workflow?.Step, Code = r.Workflow?.Code, ObservationCode = r.Observation?.Code } : null;
    public override string ToString() => nameof(ManageServerAgentWorkflowCommand);
}
public sealed class ManageServerAgentWorkflowCommandHandler(ServerAgentWorkflowService service)
    : IRequestHandler<ManageServerAgentWorkflowCommand, ServerAgentWorkflowOverview>
{
    public async Task<ServerAgentWorkflowOverview> Handle(ManageServerAgentWorkflowCommand request, CancellationToken ct)
    {
        try { return await service.ManageAsync(request, ct); }
        catch { service.DiscardPendingChanges(); throw; }
    }
}
