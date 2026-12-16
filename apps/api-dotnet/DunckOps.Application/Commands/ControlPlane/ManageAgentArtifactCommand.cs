using System.Text.Json.Serialization;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

public sealed record ManageAgentArtifactCommand(Guid CompanyId, Guid UserId, Guid ServerId, bool Upload,
    [property: JsonIgnore] Stream? Content = null) : IRequest<AgentArtifactStatus>, IAuditableCommand
{
    public string ActionName => Upload ? "server.agent.artifact.upload" : "server.agent.artifact.inspect";
    public string EntityType => "Server";
    public Guid? EntityId => ServerId;
    public object AuditMetadata => new { ServerId, Upload };
    public object? AuditResultMetadata(object? value) => value is AgentArtifactStatus s ? new { s.Ready, s.Sha256, s.Bytes } : null;
    public override string ToString() => nameof(ManageAgentArtifactCommand);
}
public sealed class ManageAgentArtifactCommandHandler(IAuthorizationService authorization, IApplicationDbContext context, IAgentArtifactStore store)
    : IRequestHandler<ManageAgentArtifactCommand, AgentArtifactStatus>
{
    public async Task<AgentArtifactStatus> Handle(ManageAgentArtifactCommand r, CancellationToken ct)
    {
        if (!await authorization.HasRoleAtLeastAsync(r.CompanyId, r.UserId, "admin", ct) ||
            !await context.Servers.AsNoTracking().AnyAsync(x => x.Id == r.ServerId && x.CompanyId == r.CompanyId && x.IsActive, ct)) throw new ForbiddenException();
        try { return r.Upload ? await store.UploadAsync(r.Content!, ct) : await store.StatusAsync(ct); }
        catch (Exception) when (!ct.IsCancellationRequested)
        { throw new BusinessException(LocalizedText.Select("O archive não corresponde à aprovação, ao tamanho ou ao espaço disponível. Nenhuma imagem foi instalada no alvo.",
            "The archive does not match approval, size, or available space. No image was installed on the target."), "server.agent_artifact_invalid"); }
    }
}
