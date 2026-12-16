using System.Text.Json;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Services;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace DunckOps.Application.Commands.EngineSources;

public sealed record SourceHostInfo(Guid HostId, string Name, Guid? ServerId)
{
    public Guid? ServerAgentBindingId { get; init; }
}

public sealed record EngineSourceDto(Guid SourceId, Guid HostId, string ContainerId, Guid ProjectId, string Engine,
    string DatabaseName, string Name, string Scope, Guid? StorageConfigId, string State, bool IsActive, bool IsRestoreTarget, bool HasCredentials)
{
    public SourceHostInfo? SourceHostInfo { get; init; }
    public Guid? DatabaseInstanceId { get; init; }
    public Guid? OriginSourceId { get; init; }
}

public sealed record ListEngineSourcesQuery(Guid CompanyId, Guid UserId) : IRequest<IReadOnlyList<EngineSourceDto>>;

public sealed record RegisterEngineSourceCommand(Guid CompanyId, Guid UserId, Guid ProjectId, string ContainerId,
    string Engine, string Scope, string DatabaseName, string Name, Guid? StorageConfigId, JsonElement? Credentials,
    Guid? ServerId = null)
    : IRequest<EngineSourceDto>, IQuotaMutationCommand, IAuditableCommand
{
    public string ActionName => "engine_source.register";
    public string EntityType => "EngineSource";
    public Guid? EntityId => null;
    public object AuditMetadata => new { Engine, Scope, ProjectId, ServerId };
    public override string ToString() => nameof(RegisterEngineSourceCommand);
}

public sealed record UpdateEngineSourceCommand(Guid CompanyId, Guid UserId, Guid SourceId, bool SetStorageConfig,
    Guid? StorageConfigId, bool SetCredentials, JsonElement? Credentials) : IRequest<EngineSourceDto>, IQuotaMutationCommand, IAuditableCommand
{
    public string ActionName => "engine_source.update";
    public string EntityType => "EngineSource";
    public Guid? EntityId => SourceId;
    public object AuditMetadata => new { SourceId, SetStorageConfig, SetCredentials };
    public override string ToString() => nameof(UpdateEngineSourceCommand);
}

public sealed record DeactivateEngineSourceCommand(Guid CompanyId, Guid UserId, Guid SourceId)
    : IRequest<Unit>, IQuotaMutationCommand, IAuditableCommand
{
    public string ActionName => "engine_source.deactivate";
    public string EntityType => "EngineSource";
    public Guid? EntityId => SourceId;
    public object AuditMetadata => new { SourceId };
}

public sealed class EngineSourceHandlers(IEngineDbContext context, IAuthorizationService authorization, IEngineRegistrationAgent agent, IEncryptionService encryption, IConfiguration configuration)
    : IRequestHandler<ListEngineSourcesQuery, IReadOnlyList<EngineSourceDto>>,
      IRequestHandler<RegisterEngineSourceCommand, EngineSourceDto>,
      IRequestHandler<UpdateEngineSourceCommand, EngineSourceDto>,
      IRequestHandler<DeactivateEngineSourceCommand, Unit>
{
    private async Task<Company> Authorize(Guid companyId, Guid userId, CancellationToken ct)
    {
        if (!await authorization.HasRoleAtLeastAsync(companyId, userId, "admin", ct) ||
            !await context.Users.AsNoTracking().AnyAsync(u => u.Id == userId && u.IsActive && u.Status == UserStatus.Active, ct)) throw new ForbiddenException();
        return await context.Companies.AsNoTracking().SingleOrDefaultAsync(c => c.Id == companyId && c.IsActive, ct) ?? throw new ForbiddenException();
    }

    private async Task Storage(Guid companyId, Guid projectId, Guid? storageId, CancellationToken ct)
    {
        if (!await context.Projects.AsNoTracking().AnyAsync(p => p.CompanyId == companyId && p.Id == projectId && p.IsActive, ct)) throw new ForbiddenException();
        if (storageId.HasValue && !await context.StorageConfigs.AsNoTracking().AnyAsync(s => s.CompanyId == companyId &&
            s.ProjectId == projectId && s.Id == storageId && s.IsActive, ct)) throw new ForbiddenException("Storage fora do projeto.");
    }

    private void Credentials(EngineSource source, JsonElement? credentials)
    {
        if (!credentials.HasValue || credentials.Value.ValueKind == JsonValueKind.Null)
        {
            source.CredentialSecretId = null;
            return;
        }
        var value = credentials.Value;
        if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count() != 2 ||
            !value.TryGetProperty("username", out var username) || !value.TryGetProperty("password", out var password) ||
            username.ValueKind != JsonValueKind.String || password.ValueKind != JsonValueKind.String ||
            username.GetString() is not { Length: > 0 and <= 256 } user || user.Any(char.IsControl) ||
            password.GetString() is not { Length: > 0 and <= 4096 }) throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Credenciais inválidas.", "Invalid credentials."));
        var secret = new Secret
        {
            CompanyId = source.CompanyId, Name = $"engine-source-{source.Id:N}-credentials",
            Provider = SecretProvider.Local, EncryptedValue = encryption.Encrypt(value.GetRawText())
        };
        context.Secrets.Add(secret);
        source.CredentialSecretId = secret.Id;
    }

    private static EngineSourceDto Dto(EngineSource s, SourceHostInfo host) => new(s.Id, s.HostId, s.ContainerId, s.ProjectId, s.Engine,
        s.DatabaseName, s.Name, s.Scope, s.StorageConfigId, s.State, s.IsActive, s.IsRestoreTarget, s.CredentialSecretId.HasValue)
        { SourceHostInfo = host, DatabaseInstanceId = s.DatabaseInstanceId, OriginSourceId = s.OriginSourceId };

    public async Task<IReadOnlyList<EngineSourceDto>> Handle(ListEngineSourcesQuery request, CancellationToken ct)
    {
        await Authorize(request.CompanyId, request.UserId, ct);
        return await (from source in context.EngineSources.AsNoTracking()
                      join host in context.EngineHosts.AsNoTracking()
                          on new { source.CompanyId, source.HostId } equals new { host.CompanyId, HostId = host.Id }
                      where source.CompanyId == request.CompanyId
                      orderby source.Name
                      select new EngineSourceDto(source.Id, source.HostId, source.ContainerId, source.ProjectId, source.Engine,
                          source.DatabaseName, source.Name, source.Scope, source.StorageConfigId, source.State, source.IsActive,
                          source.IsRestoreTarget, source.CredentialSecretId.HasValue)
                            { SourceHostInfo = new SourceHostInfo(host.Id, host.Name, host.ServerId) { ServerAgentBindingId = host.ServerAgentBindingId },
                                DatabaseInstanceId = source.DatabaseInstanceId, OriginSourceId = source.OriginSourceId }).ToListAsync(ct);
    }

    public Task<EngineSourceDto> Handle(RegisterEngineSourceCommand request, CancellationToken ct) => RegisterAsync(request, null, ct);

    // Called under the provisioning command's quota lease; persist with DatabaseInstance in one SaveChanges.
    public Task<EngineSourceDto> RegisterProvisionedAsync(RegisterEngineSourceCommand request, DatabaseInstance database, CancellationToken ct)
        => RegisterAsync(request, database, ct);

    private async Task<EngineSourceDto> RegisterAsync(RegisterEngineSourceCommand request, DatabaseInstance? provisionedDatabase, CancellationToken ct)
    {
        _ = await Authorize(request.CompanyId, request.UserId, ct);
        if (!EngineOperationRegistry.SourceEngines.Contains(request.Engine, StringComparer.Ordinal) ||
            request.Name is not { Length: > 0 and <= 256 } || request.Name.Any(char.IsControl) ||
            request.Scope != "instance" || request.DatabaseName != "") throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Fonte inválida.", "Invalid source."));
        await Storage(request.CompanyId, request.ProjectId, request.StorageConfigId, ct);

        Guid? serverId = null;
        Guid? bindingId = null;
        EngineRegistrationInspection inspection;
        EngineRegistrationHost hostInfo;

        if (request.ServerId is { } explicitServerId)
        {
            if (explicitServerId == Guid.Empty ||
                !await context.Servers.AsNoTracking().AnyAsync(s => s.CompanyId == request.CompanyId && s.Id == explicitServerId && s.IsActive, ct))
                throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Servidor configurado inválido.", "Invalid configured server."), "engine_source.server_invalid");

            var binding = await context.ServerAgentBindings.AsNoTracking()
                .SingleOrDefaultAsync(b => b.CompanyId == request.CompanyId && b.ServerId == explicitServerId && b.IsActive && b.State == "active", ct)
                ?? throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Servidor exige vínculo de agente ativo.", "Server requires an active agent binding."), "server_agent.binding_not_active");

            var target = new ServerAgentExecutionTarget(request.CompanyId, explicitServerId, binding.Id, binding.AgentInstanceId, binding.Revision);
            inspection = await agent.InspectAsync(target, request.ContainerId, request.Engine, request.Scope, request.DatabaseName, ct);
            hostInfo = await agent.GetHostAsync(target, ct);
            serverId = explicitServerId;
            bindingId = binding.Id;
        }
        else
        {
            var boundSetting = configuration["ENGINE_OPERATIONS_SERVER_ID"];
            if (!string.IsNullOrWhiteSpace(boundSetting))
            {
                if (!Guid.TryParseExact(boundSetting, "D", out var boundId) || !await context.Servers.AsNoTracking().AnyAsync(s =>
                    s.CompanyId == request.CompanyId && s.Id == boundId && s.IsActive, ct)) throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Servidor configurado inválido.", "Invalid configured server."));
                if (await context.ServerAgentBindings.AsNoTracking().AnyAsync(b => b.CompanyId == request.CompanyId && b.ServerId == boundId && b.IsActive, ct))
                    throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Servidor possui vínculo de agente dedicado; informe serverId explicitamente.", "Server has a dedicated agent binding; provide serverId explicitly."), "engine_source.explicit_server_required");
                serverId = boundId;
            }
            inspection = await agent.InspectAsync(request.CompanyId, request.ContainerId, request.Engine, request.Scope, request.DatabaseName, ct);
            hostInfo = await agent.GetHostAsync(ct);
        }

        if (provisionedDatabase != null && (provisionedDatabase.CompanyId != request.CompanyId || provisionedDatabase.ProjectId != request.ProjectId
            || provisionedDatabase.Engine != DatabaseEngineSupport.Resolve(request.Engine, null) || provisionedDatabase.IsTemporary
            || provisionedDatabase.ContainerId != inspection.ContainerId
            || provisionedDatabase.ServerId != serverId
            || request.Scope == "database" && provisionedDatabase.DatabaseName != request.DatabaseName))
            throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Vínculo provisionado inválido.", "Invalid provisioned binding."));

        if (inspection.AgentId != hostInfo.AgentId) throw new ForbiddenException("Identidade do agente mudou.");
        var host = await context.EngineHosts.SingleOrDefaultAsync(h => h.CompanyId == request.CompanyId && h.AgentId == hostInfo.AgentId, ct);
        if (host == null)
        {
            if (bindingId.HasValue && await context.EngineHosts.AsNoTracking().AnyAsync(h => h.CompanyId == request.CompanyId && h.ServerAgentBindingId == bindingId.Value, ct))
                throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Vínculo do host exige reconciliação administrativa.", "Host binding requires administrative reconciliation."), "engine_source.host_binding_conflict");
            host = new EngineHost { CompanyId = request.CompanyId, AgentId = hostInfo.AgentId, Name = hostInfo.Name, ServerId = serverId, ServerAgentBindingId = bindingId };
            context.EngineHosts.Add(host);
        }
        else if (host.ServerId != serverId || host.ServerAgentBindingId != bindingId)
            throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Vínculo do host exige reconciliação administrativa.", "Host binding requires administrative reconciliation."), "engine_source.host_binding_conflict");

        var source = await context.EngineSources.SingleOrDefaultAsync(s => s.CompanyId == request.CompanyId && s.HostId == host.Id &&
            s.Engine == request.Engine && s.ContainerId == inspection.ContainerId && s.DatabaseName == request.DatabaseName, ct);
        if (source?.IsActive == true || source?.IsRestoreTarget == true || source is { State: "reserved" or "reconciliation_required" })
            throw new ArgumentException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Fonte já registrada ou reservada.", "Source already registered or reserved."));
        // Instance-scoped sources need the explicit provisioning identity above;
        // never infer that association from a database display name.
        var linkedDatabase = provisionedDatabase?.Id;
        if (source == null)
        {
            source = new EngineSource { CompanyId = request.CompanyId, ProjectId = request.ProjectId, HostId = host.Id,
                Engine = request.Engine, ContainerId = inspection.ContainerId, DatabaseName = request.DatabaseName, Scope = request.Scope };
            context.EngineSources.Add(source);
        }
        else if (source.ProjectId != request.ProjectId) throw new ForbiddenException("Fonte pertence a outro projeto.");
        source.Name = request.Name;
        source.DatabaseInstanceId = linkedDatabase;
        source.StorageConfigId = request.StorageConfigId;
        source.State = "active";
        source.Activate();
        Credentials(source, request.Credentials);
        if (provisionedDatabase == null) await context.SaveChangesAsync(ct);
        return Dto(source, new SourceHostInfo(host.Id, host.Name, host.ServerId) { ServerAgentBindingId = host.ServerAgentBindingId });
    }

    public async Task<EngineSourceDto> Handle(UpdateEngineSourceCommand request, CancellationToken ct)
    {
        _ = await Authorize(request.CompanyId, request.UserId, ct);
        var source = await context.EngineSources.SingleOrDefaultAsync(s => s.CompanyId == request.CompanyId && s.Id == request.SourceId, ct) ?? throw new ForbiddenException();
        await Storage(request.CompanyId, source.ProjectId, request.SetStorageConfig ? request.StorageConfigId : source.StorageConfigId, ct);
        if (request.SetStorageConfig) source.StorageConfigId = request.StorageConfigId;
        if (request.SetCredentials) Credentials(source, request.Credentials);
        source.MarkAsUpdated();
        await context.SaveChangesAsync(ct);
        var host = await context.EngineHosts.AsNoTracking().Where(h => h.CompanyId == request.CompanyId && h.Id == source.HostId)
            .Select(h => new SourceHostInfo(h.Id, h.Name, h.ServerId) { ServerAgentBindingId = h.ServerAgentBindingId }).SingleAsync(ct);
        return Dto(source, host);
    }

    public async Task<Unit> Handle(DeactivateEngineSourceCommand request, CancellationToken ct)
    {
        _ = await Authorize(request.CompanyId, request.UserId, ct);
        var source = await context.EngineSources.SingleOrDefaultAsync(s => s.CompanyId == request.CompanyId && s.Id == request.SourceId, ct) ?? throw new ForbiddenException();
        if (source.IsRestoreTarget || source.State != "active" || await context.EngineSources.AsNoTracking().AnyAsync(s =>
            s.CompanyId == request.CompanyId && s.OriginSourceId == source.Id && (s.IsActive || s.State == "reserved" || s.State == "reconciliation_required"), ct) ||
            await context.EngineActors.AsNoTracking().AnyAsync(a =>
            a.CompanyId == request.CompanyId && a.SourceId == source.Id && a.State != "stopped" && a.State != "removed" &&
                !(a.Engine == "cassandra" && a.Kind == "collector" && a.State == "failed"), ct) ||
            await context.EngineOperationExecutions.AsNoTracking().AnyAsync(e => e.CompanyId == request.CompanyId && e.SourceId == source.Id &&
                e.State != "completed" && e.State != "failed" && e.State != "cancelled", ct))
            throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Fonte possui recursos retidos; reconciliação obrigatória.", "Source holds retained resources; reconciliation required."), "engine_source.resources_retained");
        source.Deactivate();
        await context.SaveChangesAsync(ct);
        return Unit.Value;
    }
}
