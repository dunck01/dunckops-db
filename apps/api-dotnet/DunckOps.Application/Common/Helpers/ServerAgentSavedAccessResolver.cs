using System.Text.Json.Serialization;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Common.Helpers;

public sealed class ServerAgentSavedAccess(string privateKey, AgentAdministrativeExecution execution,
    string host, int port, string fingerprint, Guid secretId, string encryptedValue)
{
    [JsonIgnore] public string PrivateKey { get; } = privateKey;
    public AgentAdministrativeExecution Execution { get; } = execution;
    public string Host { get; } = host;
    public int Port { get; } = port;
    public string Fingerprint { get; } = fingerprint;
    public bool Matches(ServerAgentPreparationAttempt attempt) => attempt.Host == Host && attempt.SshPort == Port &&
        attempt.ExpectedFingerprint == Fingerprint && attempt.SshUser == Execution.User && attempt.SshKeySecretId == secretId;
    public Task<bool> SecretStillMatchesAsync(IApplicationDbContext context, Guid companyId, CancellationToken ct) =>
        context.Secrets.AsNoTracking().AnyAsync(x => x.Id == secretId && x.CompanyId == companyId && x.IsActive && x.EncryptedValue == encryptedValue, ct);
    public override string ToString() => nameof(ServerAgentSavedAccess);
}

public static class ServerAgentSavedAccessResolver
{
    public static async Task RequireTemporaryRootAsync(IAgentAdministrativeAccessProbe probe, string host, int port,
        string? privateKey, string? password, string fingerprint, CancellationToken ct)
    {
        if (await probe.CheckAsync(host, port, "root", privateKey, fingerprint, ct, password) != AgentAdministrativeAccessStatus.Ready)
            throw new BusinessException(LocalizedText.Select(
                "O acesso administrativo não foi confirmado. Confira a credencial e as permissões; nenhuma preparação foi enviada.",
                "Administrative access was not confirmed. Check the credential and permissions; no preparation was dispatched."),
                "server.agent_administrative_access_unconfirmed");
    }
    public static async Task<ServerAgentSavedAccess> LoadAsync(IApplicationDbContext context,
        IServerBootstrapDbContext bootstrap, IServerAgentDbContext agents, IEncryptionService encryption,
        Guid companyId, Guid userId, Guid serverId, Guid bindingId, Guid attemptId, CancellationToken ct, bool allowReconciliation = false)
    {
        var attempt = await agents.ServerAgentPreparationAttempts.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == attemptId && x.CompanyId == companyId && x.ServerId == serverId && x.BindingId == bindingId && x.IsActive, ct)
            ?? throw Unavailable();
        if (attempt.RequestedByUserId != userId) throw new ForbiddenException();
        if (attempt.State is not ("reserved" or "ledger_ready" or "credential_staged") &&
            !(allowReconciliation && attempt.State is "reconciliation_required" or "dispatching")) throw Unavailable();
        if (!await agents.ServerAgentBindings.AsNoTracking().AnyAsync(x => x.Id == bindingId && x.CompanyId == companyId &&
            x.ServerId == serverId && x.IsActive && x.State == "pending", ct)) throw Unavailable();
        if (!await context.Servers.AsNoTracking().AnyAsync(x => x.Id == serverId && x.CompanyId == companyId && x.IsActive &&
            x.Host == attempt.Host && x.SshPort == attempt.SshPort && x.SshUser == attempt.SshUser &&
            x.SshKeySecretId == attempt.SshKeySecretId && x.HostKeyFingerprint == attempt.ExpectedFingerprint, ct) ||
            attempt.SshUser != "db-pitr-agent") throw Unavailable();
        await ServerBootstrapGuard.EnsureResolvedAsync(bootstrap, companyId, serverId, ct);
        if (!await bootstrap.ServerBootstrapOperations.AsNoTracking().AnyAsync(x => x.CompanyId == companyId &&
            x.ServerId == serverId && x.State == ServerBootstrapState.Completed && x.ServiceKeySecretId == attempt.SshKeySecretId &&
            x.Host == attempt.Host && x.SshPort == attempt.SshPort && x.ExpectedFingerprint == attempt.ExpectedFingerprint, ct)) throw Unavailable();
        var secret = await context.Secrets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == attempt.SshKeySecretId &&
            x.CompanyId == companyId && x.IsActive, ct) ?? throw Unavailable();
        return new ServerAgentSavedAccess(encryption.Decrypt(secret.EncryptedValue), new(attempt.SshUser, true),
            attempt.Host, attempt.SshPort, attempt.ExpectedFingerprint, attempt.SshKeySecretId, secret.EncryptedValue);
    }

    public static async Task<ServerAgentSavedAccess> RequireReadyAsync(IApplicationDbContext context,
        IServerBootstrapDbContext bootstrap, IServerAgentDbContext agents, IEncryptionService encryption,
        IAgentAdministrativeAccessProbe probe, Guid companyId, Guid userId, Guid serverId, Guid bindingId, Guid attemptId, CancellationToken ct,
        bool allowReconciliation = false)
    {
        var access = await LoadAsync(context, bootstrap, agents, encryption, companyId, userId, serverId, bindingId, attemptId, ct, allowReconciliation);
        var status = await probe.CheckAsync(access.Host, access.Port, access.Execution.User, access.PrivateKey, access.Fingerprint, ct);
        if (status == AgentAdministrativeAccessStatus.AdditionalAccessRequired)
            throw new BusinessException(LocalizedText.Select(
                "O SSH cadastrado conecta ao servidor, mas não possui a permissão administrativa necessária. Informe um acesso root temporário para esta etapa.",
                "The registered SSH access connects to the server but lacks the required administrative permission. Provide temporary root access for this step."),
                "server.agent_saved_access_insufficient");
        if (status != AgentAdministrativeAccessStatus.Ready)
            throw new BusinessException(LocalizedText.Select(
                "Não foi possível verificar o SSH cadastrado. Confira a conexão antes de continuar. Nenhuma etapa administrativa foi enviada.",
                "The registered SSH access could not be checked. Verify the connection before continuing. No administrative step was dispatched."),
                "server.agent_saved_access_unavailable");
        return access;
    }

    private static BusinessException Unavailable() => new(LocalizedText.Select(
        "A preparação do agente não está disponível ou os dados do servidor foram alterados.",
        "Agent preparation is unavailable or the server details have changed."), "server.agent_preparation_unavailable");
}
