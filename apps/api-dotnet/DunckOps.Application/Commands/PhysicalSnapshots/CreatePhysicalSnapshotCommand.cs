using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Interfaces;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace DunckOps.Application.Commands.PhysicalSnapshots;

public sealed record CreatePhysicalSnapshotCommand(Guid CompanyId, Guid UserId, PhysicalSnapshotInput Input)
    : IRequest<PhysicalSnapshotResult>, IAuditableCommand
{
    public string ActionName => "physical_snapshot.prepare";
    public string EntityType => "PhysicalSnapshot";
    public Guid? EntityId => null;
    public object AuditMetadata => new { Input.Engine, Scope = "instance" };
    public object? AuditResultMetadata(object? response) => response is PhysicalSnapshotResult result
        ? new { result.SnapshotId } : null;
    public override string ToString() => nameof(CreatePhysicalSnapshotCommand);
}

public sealed class CreatePhysicalSnapshotCommandValidator : AbstractValidator<CreatePhysicalSnapshotCommand>
{
    public CreatePhysicalSnapshotCommandValidator()
    {
        RuleFor(x => x.Input).NotNull();
        When(x => x.Input != null, () =>
        {
            RuleFor(x => x.Input.Engine).Must(x => x is "mysql" or "mariadb");
            RuleFor(x => x.Input.SourceContainer).NotEmpty().MaximumLength(128)
                .Matches("\\A[a-zA-Z0-9][a-zA-Z0-9_.-]{0,127}\\z");
            RuleFor(x => x.Input.Username).NotEmpty().MaximumLength(128).Must(NoControls);
            RuleFor(x => x.Input.Password).NotEmpty().MaximumLength(4096).Must(NoControls);
            RuleFor(x => x.Input.AllowBriefLocks).Equal(true)
                .WithMessage(DunckOps.Application.Common.Helpers.LocalizedText.Select("Consentimento explícito para bloqueios breves obrigatório.", "Explicit consent for brief locks is required."));
        });
    }

    private static bool NoControls(string? value) => value != null && !value.Any(char.IsControl);
}

public sealed class CreatePhysicalSnapshotCommandHandler(IAuthorizationService authorization,
    IEngineDbContext context, IPhysicalSnapshotRunner runner, IEngineSourceRegistry sources)
    : IRequestHandler<CreatePhysicalSnapshotCommand, PhysicalSnapshotResult>
{
    public async Task<PhysicalSnapshotResult> Handle(CreatePhysicalSnapshotCommand request, CancellationToken cancellationToken)
    {
        if (!await authorization.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
            throw new ForbiddenException();
        var company = await context.Companies.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == request.CompanyId && c.IsActive, cancellationToken);
        if (company == null) throw new ForbiddenException();
        if (!runner.Enabled)
            throw new ServiceUnavailableException("Snapshots fisicos desabilitados.", "physical_snapshot.disabled");

        var source = await sources.RequireAsync(request.CompanyId, request.Input.Engine,
            JsonSerializer.SerializeToElement(new { sourceContainer = request.Input.SourceContainer }), "snapshot", cancellationToken);
        var host = await context.EngineHosts.AsNoTracking()
            .SingleOrDefaultAsync(h => h.CompanyId == request.CompanyId && h.Id == source.HostId, cancellationToken);
        ServerAgentExecutionTarget? target = null;
        if (host?.ServerAgentBindingId is { } bindingId)
        {
            if (host.ServerId is not { } serverId || serverId == Guid.Empty)
                throw new ForbiddenException("Host vinculado sem servidor valido.", "engine_source.host_binding_conflict");
            var binding = await context.ServerAgentBindings.AsNoTracking()
                .SingleOrDefaultAsync(b => b.CompanyId == request.CompanyId && b.Id == bindingId && b.ServerId == serverId &&
                    b.IsActive && b.State == "active", cancellationToken)
                ?? throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Vínculo do agente remoto inativo ou pendente de reconciliação.", "Remote agent binding inactive or pending reconciliation."), "server_agent.binding_not_active");
            target = new ServerAgentExecutionTarget(request.CompanyId, serverId, binding.Id, binding.AgentInstanceId, binding.Revision);
        }

        // Full datadir of this local instance; no Backup registration or scheduling.
        return await runner.PrepareAsync(new PhysicalSnapshotAgentRequest
        {
            CompanyId = request.CompanyId, SnapshotId = Guid.NewGuid(), Engine = request.Input.Engine,
            SourceContainer = source.ContainerId, Username = request.Input.Username,
            Password = request.Input.Password, AllowBriefLocks = request.Input.AllowBriefLocks,
            Target = target
        }, cancellationToken);
    }
}
