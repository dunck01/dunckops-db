using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Interfaces.Adapters;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using DunckOps.Application.DTOs;
using DunckOps.Application.Services;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

public record CreateDatabaseInstanceCommand(
    Guid CompanyId,
    Guid UserId,
    Guid ProjectId,
    string Name,
    string Provider,
    Guid? ServerId,
    Guid? StorageConfigId,
    string? ConnectionString,
    string? Engine,
    bool? EnableBackupEncryption = null,
    bool? IsProvision = null,
    string? PostgresVersion = null,
    string? DbUsername = null,
    string? DbPassword = null,
    string? RequestHost = null,
    bool NativeProtectionIoAccepted = false
) : IRequest<DatabaseInstanceDto>, IQuotaMutationCommand
{
    public override string ToString() => nameof(CreateDatabaseInstanceCommand);
}


public class CreateDatabaseInstanceCommandHandler : IRequestHandler<CreateDatabaseInstanceCommand, DatabaseInstanceDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IControlPlaneOrchestrator _orchestrator;
    private readonly IEncryptionService _encryptionService;
    private readonly IDockerAgentRunner _dockerRunner;
    private readonly Microsoft.Extensions.Configuration.IConfiguration _configuration;
    private readonly IBackgroundJobService _backgroundJobService;
    private readonly IEngineAdapterRegistry _adapters;
    private readonly DunckOps.Application.Commands.EngineSources.EngineSourceHandlers _engineSources;
    private readonly IServerAgentDbContext _agentContext;
    private readonly IEngineInitialProtectionJobs _initialProtection;
    private readonly IRemoteEngineProvisioner _remoteProvisioner;

    public CreateDatabaseInstanceCommandHandler(
        IApplicationDbContext context,
        IAuthorizationService authorizationService,
        IControlPlaneOrchestrator orchestrator,
        IEncryptionService encryptionService,
        IDockerAgentRunner dockerRunner,
        Microsoft.Extensions.Configuration.IConfiguration configuration,
        IBackgroundJobService backgroundJobService,
        IEngineAdapterRegistry adapters,
        DunckOps.Application.Commands.EngineSources.EngineSourceHandlers engineSources,
        IServerAgentDbContext agentContext,
        IEngineInitialProtectionJobs initialProtection,
        IRemoteEngineProvisioner remoteProvisioner)
    {
        _context = context;
        _authorizationService = authorizationService;
        _orchestrator = orchestrator;
        _encryptionService = encryptionService;
        _dockerRunner = dockerRunner;
        _configuration = configuration;
        _backgroundJobService = backgroundJobService;
        _adapters = adapters;
        _engineSources = engineSources;
        _agentContext = agentContext;
        _initialProtection = initialProtection;
        _remoteProvisioner = remoteProvisioner;
    }

    public async Task<DatabaseInstanceDto> Handle(CreateDatabaseInstanceCommand request, CancellationToken cancellationToken)
    {
        if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
        {
            throw new ForbiddenException();
        }

        var company = await _context.Companies.FirstOrDefaultAsync(c => c.Id == request.CompanyId, cancellationToken);
        if (company is null || !company.IsActive || !await _context.Projects.AsNoTracking().AnyAsync(
            p => p.Id == request.ProjectId && p.CompanyId == request.CompanyId && p.IsActive, cancellationToken))
            throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Projeto ativo da empresa não encontrado.", "Active company project not found."));
        if (request.ServerId.HasValue && !await _context.Servers.AsNoTracking().AnyAsync(
            s => s.Id == request.ServerId && s.CompanyId == request.CompanyId && s.IsActive, cancellationToken))
            throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Servidor não pertence à empresa.", "Server does not belong to the company."));
        if (request.StorageConfigId.HasValue && !await _context.StorageConfigs.AsNoTracking().AnyAsync(
            s => s.Id == request.StorageConfigId && s.CompanyId == request.CompanyId
                && s.ProjectId == request.ProjectId && s.IsActive, cancellationToken))
            throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Storage ativo não pertence ao projeto da empresa.", "Active storage does not belong to the company project."));
        var requestedEngine = DatabaseEngineSupport.Resolve(request.Engine, request.ConnectionString);

        if (request.IsProvision == true && string.Equals(request.Provider, "docker", StringComparison.OrdinalIgnoreCase))
        {
            // A server with a dedicated agent gets native engines through that agent; everything else keeps the global-agent guard.
            var remoteBinding = requestedEngine != DatabaseEngine.Postgresql && request.ServerId is { } remoteServerId
                ? await _agentContext.ServerAgentBindings.AsNoTracking().SingleOrDefaultAsync(b => b.CompanyId == request.CompanyId &&
                    b.ServerId == remoteServerId && b.IsActive && b.State == "active", cancellationToken)
                : null;
            if (remoteBinding == null)
                await DedicatedAgentOperationGuard.RejectGlobalMutationAsync(_agentContext.ServerAgentBindings, request.CompanyId, request.ServerId, cancellationToken);
            var remoteTarget = remoteBinding == null ? null
                : new ServerAgentExecutionTarget(request.CompanyId, remoteBinding.ServerId, remoteBinding.Id, remoteBinding.AgentInstanceId, remoteBinding.Revision);
            if (requestedEngine != DatabaseEngine.Postgresql)
            {
                if (!string.IsNullOrWhiteSpace(request.ConnectionString) && requestedEngine is not (DatabaseEngine.Mysql or DatabaseEngine.Mariadb or DatabaseEngine.Mongodb))
                    throw new BusinessException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Cópia nativa desta engine ainda não está disponível. Nenhum destino foi criado.", "Native copy for this engine is not available yet. No destination was created."));
                if (remoteTarget != null && !string.IsNullOrWhiteSpace(request.ConnectionString))
                    throw new BusinessException(LocalizedText.Select("Cópia de outro banco ainda não está disponível em servidor remoto. Crie um banco vazio. Nenhum destino foi criado.",
                        "Copying another database is not available on a remote server yet. Create an empty database. No destination was created."), "provisioning.remote_copy_unavailable");
                var engineUser = string.IsNullOrWhiteSpace(request.DbUsername)
                    ? (requestedEngine == DatabaseEngine.Cassandra ? "dunckops" : "root")
                    : request.DbUsername.Trim();
                var enginePass = string.IsNullOrWhiteSpace(request.DbPassword)
                    ? Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24)) + "aA1!"
                    : request.DbPassword;
                var engineDbName = requestedEngine switch
                {
                    // Keyspace names allow only letters, digits and underscores, starting with a letter.
                    DatabaseEngine.Cassandra => CassandraKeyspaceName(request.Name),
                    _ => request.Name.Trim()
                };
                if (requestedEngine == DatabaseEngine.Cassandra && (engineUser.Length > 128 || !System.Text.RegularExpressions.Regex.IsMatch(engineUser, @"\A[a-zA-Z][a-zA-Z0-9_]{0,127}\z")
                    || engineUser.Equals("cassandra", StringComparison.OrdinalIgnoreCase)))
                    throw new BusinessException(LocalizedText.Select("Informe uma role Cassandra com letras, números e sublinhado, diferente de cassandra.", "Enter a Cassandra role with letters, digits and underscores, other than cassandra."), "provisioning.cassandra_role_invalid");
                var engineStr = requestedEngine.ToString().ToLowerInvariant();

                var containerRequest = new DockerEngineContainerRequest(
                    Engine: engineStr,
                    Name: request.Name,
                    Version: request.PostgresVersion,
                    DatabaseName: engineDbName,
                    Username: engineUser,
                    Password: enginePass,
                    CompanyId: request.CompanyId,
                    SourceConnectionString: request.ConnectionString,
                    // Cassandra: an API-issued operation id lets the agent's cleanup report be bound to this request.
                    OperationId: requestedEngine == DatabaseEngine.Cassandra ? Guid.NewGuid() : null,
                    ProjectId: request.ProjectId
                );
                var containerResult = remoteTarget != null
                    ? await _remoteProvisioner.CreateAsync(remoteTarget, containerRequest, cancellationToken)
                    : await _dockerRunner.CreateEngineContainerAsync(containerRequest, cancellationToken);

                try
                {
                // A remote database is published on the server's loopback; the control plane reaches it only through the agent.
                (string Host, int Port) endpoint = remoteTarget != null
                    ? ("127.0.0.1", containerResult.HostPort is > 0 and <= 65535 ? containerResult.HostPort
                        : throw new ServiceUnavailableException(LocalizedText.Select("Agente remoto não confirmou a porta publicada.", "The remote agent did not confirm the published port."), "docker_agent.invalid_provisioning_proof"))
                    : ProvisionedDatabaseEndpoint.ForCreation(containerResult, _configuration);
                var dockerHost = endpoint.Host;
                var uriHost = dockerHost.Contains(':') ? $"[{dockerHost.Trim('[', ']')}]" : dockerHost;

                string generatedConnectionString = requestedEngine switch
                {
                    DatabaseEngine.Mongodb => $"mongodb://{Uri.EscapeDataString(engineUser)}:{Uri.EscapeDataString(enginePass)}@{uriHost}:{endpoint.Port}/{Uri.EscapeDataString(engineDbName)}?authSource=admin&directConnection=true",
                    // Managed engine containers communicate only over the private Docker network;
                    // their stock MySQL/MariaDB images do not enable server-side TLS by default.
                    DatabaseEngine.Mysql or DatabaseEngine.Mariadb => $"mysql://{Uri.EscapeDataString(engineUser)}:{Uri.EscapeDataString(enginePass)}@{uriHost}:{endpoint.Port}/{Uri.EscapeDataString(engineDbName)}?sslMode=Disabled",
                    DatabaseEngine.Cassandra => new System.Data.Common.DbConnectionStringBuilder
                    {
                        ["Contact Points"] = dockerHost,
                        ["Port"] = endpoint.Port,
                        ["Username"] = engineUser,
                        ["Password"] = enginePass,
                        ["Default Keyspace"] = engineDbName
                    }.ConnectionString,
                    _ => $"postgresql://{Uri.EscapeDataString(engineUser)}:{Uri.EscapeDataString(enginePass)}@{dockerHost}:{containerResult.HostPort}/{Uri.EscapeDataString(engineDbName)}"
                };

                var engineSecret = new Secret
                {
                    CompanyId = request.CompanyId,
                    Name = $"database-{request.Name}-connection-string",
                    EncryptedValue = _encryptionService.Encrypt(generatedConnectionString),
                    Provider = SecretProvider.Local
                };
                _context.Secrets.Add(engineSecret);

                var engineStorageConfigId = await ResolveStorageConfigIdAsync(
                    request.CompanyId,
                    request.ProjectId,
                    request.StorageConfigId,
                    engineDbName,
                    cancellationToken);

                var provisionDatabase = DatabaseInstance.Create(
                    companyId: request.CompanyId,
                    projectId: request.ProjectId,
                    name: request.Name,
                    provider: remoteTarget != null ? DatabaseProvider.RemoteAgent : DatabaseProvider.Docker,
                    serverId: request.ServerId,
                    storageConfigId: engineStorageConfigId,
                    connectionSecretId: engineSecret.Id,
                    engine: requestedEngine,
                    host: dockerHost ?? "localhost",
                    port: endpoint.Port,
                    databaseName: engineDbName
                );
                provisionDatabase.ConnectionSecret = engineSecret;
                provisionDatabase.UpdateVersion(containerResult.TargetVersion);
                provisionDatabase.SetContainerId(containerResult.ContainerId);
                if (!string.IsNullOrWhiteSpace(containerResult.BindAddress))
                    provisionDatabase.SetPublishedEndpoint(containerResult.BindAddress, containerResult.HostPort);
                // The remote agent proved readiness with the engine's own client; the control plane cannot reach that loopback.
                if (remoteTarget == null)
                using (var validation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    validation.CancelAfter(TimeSpan.FromSeconds(20));
                    if (!await _adapters.GetAdapter(requestedEngine).TestConnectionAsync(provisionDatabase, validation.Token))
                        throw new BusinessException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Control plane não autenticou no destino. Verifique rede compartilhada API/Worker/Agent, DNS, publicação e TLS; destino será compensado.", "The control plane could not authenticate to the destination. Check the shared API/Worker/Agent network, DNS, publication and TLS; the destination will be compensated."),
                            "provisioning.control_plane_connection_failed");
                }
                provisionDatabase.UpdateStatus(HealthStatus.Healthy);

                _context.DatabaseInstances.Add(provisionDatabase);
                var credentials = System.Text.Json.JsonSerializer.SerializeToElement(new { username = engineUser, password = enginePass });
                var source = await _engineSources.RegisterProvisionedAsync(new(
                    request.CompanyId, request.UserId, request.ProjectId, containerResult.ContainerId, engineStr,
                    "instance", "", request.Name,
                    engineStorageConfigId, credentials, remoteTarget?.ServerId), provisionDatabase, cancellationToken);
                await _context.SaveChangesAsync(cancellationToken);
                EngineInitialProtectionSchedule scheduled;
                try
                {
                    scheduled = await _initialProtection.ScheduleAsync(new EngineInitialProtectionRequest(
                        request.CompanyId, request.UserId, request.ProjectId, provisionDatabase.Id, source.SourceId,
                        engineStr, provisionDatabase.Version, request.NativeProtectionIoAccepted), cancellationToken);
                }
                catch
                {
                    scheduled = new(null, "protection_schedule_failed");
                }

                return new DatabaseInstanceDto(
                    Id: provisionDatabase.Id,
                    ProjectId: provisionDatabase.ProjectId,
                    ServerId: provisionDatabase.ServerId,
                    Name: provisionDatabase.Name,
                    Engine: engineStr,
                    Version: provisionDatabase.Version,
                    Host: provisionDatabase.Host ?? "",
                    Port: provisionDatabase.Port,
                    DatabaseName: provisionDatabase.DatabaseName ?? "",
                    Status: provisionDatabase.Status.ToString().ToLower(),
                    Provider: remoteTarget != null ? "remoteagent" : "docker",
                    StorageConfigId: provisionDatabase.StorageConfigId,
                    IsClone: provisionDatabase.IsClone,
                    IsTemporary: provisionDatabase.IsTemporary,
                    ClonedFromId: provisionDatabase.ClonedFromId,
                    LineageRootId: provisionDatabase.LineageRootId,
                    IsDefaultBranch: provisionDatabase.IsDefaultBranch,
                    IsProtectedBranch: provisionDatabase.IsProtectedBranch,
                    BranchRole: provisionDatabase.BranchRole.ToString().ToLower(),
                    ComputeProfile: provisionDatabase.ComputeProfile.ToString().ToLower(),
                    PromotedFromId: provisionDatabase.PromotedFromId,
                    PromotedAt: provisionDatabase.PromotedAt,
                    CreatedAt: provisionDatabase.CreatedAt,
                    UpdatedAt: provisionDatabase.UpdatedAt,
                    BackupEncryptionEnabled: false,
                    CopyCompleted: containerResult.CopyCompleted,
                    SourceVersion: containerResult.SourceVersion,
                    TargetVersion: containerResult.TargetVersion,
                    CopyProof: containerResult.CopyProof
                )
                {
                    ProtectionJobId = scheduled.JobId,
                    ProtectionPhase = scheduled.Phase
                };
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[CREATE_DATABASE_ERROR] type={ex.GetType().Name}");
                    if (requestedEngine == DatabaseEngine.Cassandra)
                    {
                        // The agent has already opened CQL to the network. A failed API connection,
                        // source registration or persistence step cannot prove the target is empty.
                        // Keep non-secret identity evidence even if the control-plane DB is unavailable.
                        Console.Error.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
                        {
                            action = "cassandra.provisioning_reconciliation_required",
                            request.CompanyId, request.ProjectId, request.ServerId,
                            containerResult.OperationId, containerResult.ContainerId, containerResult.VolumeName
                        }));
                        throw new EngineProvisioningFailureException("provisioning.cassandra_reconciliation_required", false);
                    }
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(120));
                    try
                    {
                        if (remoteTarget != null) await _remoteProvisioner.CleanupAsync(remoteTarget, containerResult, request.CompanyId, cleanup.Token);
                        else await _dockerRunner.CleanupEngineContainerAsync(containerResult, request.CompanyId, cleanup.Token);
                    }
                    catch { /* Preserve original failure; never delete resources without ownership proof. */ }
                    throw;
                }
            }

            var username = string.IsNullOrWhiteSpace(request.DbUsername) ? "postgres" : request.DbUsername.Trim();
            var password = string.IsNullOrWhiteSpace(request.DbPassword) ? "postgres" : request.DbPassword;
            var version = request.PostgresVersion?.Trim();
            if (string.IsNullOrWhiteSpace(version))
            {
                version = (await _dockerRunner.GetPostgresRuntimeVersionsAsync(cancellationToken))
                    .FirstOrDefault(item => item.IsLatest)?.Major.ToString()
                    ?? throw new BusinessException(LocalizedText.Select("Nenhuma versão PostgreSQL estável está disponível no Docker Agent.", "No stable PostgreSQL version is available on the Docker Agent."));
            }
            var databaseName = request.Name.Trim();

            if (!string.IsNullOrWhiteSpace(request.ConnectionString))
            {
                var sourceCredentials = ExtractCredentials(request.ConnectionString);
                var sourceHost = sourceCredentials.Host;
                var preflightAgentUrl = _configuration["DOCKER_AGENT_URL"] ?? "http://localhost:8080";
                var preflightDockerHost = string.IsNullOrWhiteSpace(_configuration["DOCKER_AGENT_EXTERNAL_HOST"])
                    ? (request.RequestHost ?? new Uri(preflightAgentUrl).Host)
                    : _configuration["DOCKER_AGENT_EXTERNAL_HOST"];
                if (sourceHost == "127.0.0.1" || sourceHost == "localhost" ||
                    sourceHost == preflightDockerHost ||
                    (request.RequestHost != null && sourceHost == request.RequestHost))
                {
                    sourceHost = "host.docker.internal";
                }

                var preflight = await _dockerRunner.PreflightPostgresImportAsync(
                    new PostgresImportConnection(
                        sourceHost,
                        sourceCredentials.Port,
                        sourceCredentials.DatabaseName,
                        sourceCredentials.Username,
                        sourceCredentials.Password),
                    cancellationToken);

                if (preflight.RequiresVersionUpgrade || preflight.ServerMajor < 10)
                {
                    version = !string.IsNullOrWhiteSpace(request.PostgresVersion) &&
                              int.TryParse(request.PostgresVersion.Trim(), out var reqTarget) &&
                              reqTarget >= 10
                        ? reqTarget.ToString()
                        : (preflight.RecommendedTargetMajor >= 10 ? preflight.RecommendedTargetMajor.ToString() : "17");
                }
                else if (!string.IsNullOrWhiteSpace(request.PostgresVersion) &&
                         int.TryParse(request.PostgresVersion.Trim(), out var chosenMajor) &&
                         chosenMajor >= preflight.ServerMajor)
                {
                    version = chosenMajor.ToString();
                }
                else
                {
                    version = preflight.ServerMajor.ToString();
                }
            }

            var provisionStorageConfigId = await ResolveStorageConfigIdAsync(
                request.CompanyId,
                request.ProjectId,
                request.StorageConfigId,
                databaseName,
                cancellationToken);

            var backupEnv = await BuildBackupRuntimeEnvironmentAsync(
                request.CompanyId,
                request.ProjectId,
                provisionStorageConfigId,
                request.Name,
                version,
                username,
                password,
                cancellationToken);

            DockerPostgresCloneResult? cloneResult = null;
            try
            {
                cloneResult = await _dockerRunner.CreatePostgresCloneAsync(
                    new DockerPostgresCloneRequest(
                        SourceContainer: request.Name,
                        CloneName: request.Name,
                        BackupName: "latest",
                        RecoveryTargetTime: null,
                        SourceDatabaseName: "postgres",
                        DatabaseName: databaseName,
                        Username: username,
                        Password: password,
                        SourceMode: "clean",
                        ComputeProfile: "production",
                        Environment: backupEnv.ToDictionary(k => k.Key, v => v.Value),
                        CompanyId: request.CompanyId
                    ),
                    cancellationToken);

                var dockerAgentUrl = _configuration["DOCKER_AGENT_URL"] ?? "http://localhost:8080";
                var agentHost = new Uri(dockerAgentUrl).Host;
                var fallbackHost = string.Equals(agentHost, "docker-agent", StringComparison.OrdinalIgnoreCase) ? "localhost" : agentHost;
                var dockerHost = string.IsNullOrWhiteSpace(_configuration["DOCKER_AGENT_EXTERNAL_HOST"]) ? (request.RequestHost ?? fallbackHost) : _configuration["DOCKER_AGENT_EXTERNAL_HOST"];
                var generatedConnectionString = $"postgresql://{Uri.EscapeDataString(username)}:{Uri.EscapeDataString(password)}@{dockerHost}:{cloneResult.HostPort}/{Uri.EscapeDataString(databaseName)}";

                if (!string.IsNullOrWhiteSpace(request.ConnectionString))
                {
                    var creds = ExtractCredentials(request.ConnectionString);

                    var sourceHost = creds.Host;
                    if (sourceHost == dockerHost || sourceHost == "127.0.0.1" || sourceHost == "localhost" || (request.RequestHost != null && sourceHost == request.RequestHost))
                    {
                        sourceHost = "host.docker.internal";
                    }

                    // 1. Executa o pg_dump para gerar o arquivo temporário
                    var dumpCommand = new[]
                    {
                        "/bin/sh",
                        "-c",
                        $"PGPASSWORD={ShellQuote(creds.Password)} pg_dump -h {ShellQuote(sourceHost)} -p {creds.Port} -U {ShellQuote(creds.Username)} -d {ShellQuote(creds.DatabaseName)} --no-owner --no-acl > /tmp/import.sql"
                    };

                    var dumpResult = await _dockerRunner.ExecInContainerAsync(
                        cloneResult.ContainerName,
                        dumpCommand,
                        user: "postgres",
                        cancellationToken: cancellationToken
                    );

                    if (dumpResult.Code != 0)
                    {
                        throw new BusinessException(LocalizedText.Select($"Falha ao obter dados do banco de origem ({sourceHost}:{creds.Port}): {dumpResult.StdErr}", $"Failed to read data from the source database ({sourceHost}:{creds.Port}): {dumpResult.StdErr}"));
                    }

                    // 2. Executa o psql para restaurar o dump
                    var restoreCommand = new[]
                    {
                        "/bin/sh",
                        "-c",
                        $"PGPASSWORD={ShellQuote(password)} psql -h 127.0.0.1 -U {ShellQuote(username)} -d {ShellQuote(databaseName)} -f /tmp/import.sql"
                    };

                    var restoreResult = await _dockerRunner.ExecInContainerAsync(
                        cloneResult.ContainerName,
                        restoreCommand,
                        user: "postgres",
                        cancellationToken: cancellationToken
                    );

                    // 3. Limpa o arquivo temporário
                    var cleanupCommand = new[]
                    {
                        "/bin/sh",
                        "-c",
                        "rm -f /tmp/import.sql"
                    };
                    await _dockerRunner.ExecInContainerAsync(
                        cloneResult.ContainerName,
                        cleanupCommand,
                        user: "postgres",
                        cancellationToken: cancellationToken
                    );

                    if (restoreResult.Code != 0)
                    {
                        throw new BusinessException(LocalizedText.Select($"Falha ao restaurar dump no banco de destino: {restoreResult.StdErr}", $"Failed to restore the dump into the destination database: {restoreResult.StdErr}"));
                    }
                }

                var provisionConnectionSecret = new Secret
                {
                    CompanyId = request.CompanyId,
                    Name = $"database-{request.Name}-connection-string",
                    EncryptedValue = _encryptionService.Encrypt(generatedConnectionString),
                    Provider = SecretProvider.Local
                };

                _context.Secrets.Add(provisionConnectionSecret);

                Secret? provisionEncryptionSecret = null;
                if (request.EnableBackupEncryption == true)
                {
                    byte[] keyBytes = new byte[32];
                    using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create())
                    {
                        rng.GetBytes(keyBytes);
                    }
                    string base64Key = Convert.ToBase64String(keyBytes);

                    provisionEncryptionSecret = new Secret
                    {
                        CompanyId = request.CompanyId,
                        Name = $"database-{request.Name}-backup-encryption-key",
                        EncryptedValue = _encryptionService.Encrypt(base64Key),
                        Provider = SecretProvider.Local
                    };

                    _context.Secrets.Add(provisionEncryptionSecret);
                    await _context.SaveChangesAsync(cancellationToken);
                }

                var provisionDatabase = DatabaseInstance.Create(
                    companyId: request.CompanyId,
                    projectId: request.ProjectId,
                    name: request.Name,
                    provider: DatabaseProvider.Docker,
                    serverId: request.ServerId,
                    storageConfigId: provisionStorageConfigId,
                    connectionSecretId: provisionConnectionSecret.Id,
                    engine: DatabaseEngine.Postgresql,
                    host: dockerHost ?? "localhost",
                    port: cloneResult.HostPort,
                    databaseName: databaseName
                );
                provisionDatabase.ConnectionSecret = provisionConnectionSecret;
                var provisionedContainer = (await _dockerRunner.ListContainersAsync(false, cancellationToken))
                    .FirstOrDefault(container => string.Equals(container.Name.TrimStart('/'), cloneResult.ContainerName, StringComparison.Ordinal));
                if (provisionedContainer != null && !string.IsNullOrWhiteSpace(provisionedContainer.Id))
                {
                    provisionDatabase.SetContainerId(provisionedContainer.Id);
                }
                if (cloneResult.BindAddress is { } bindAddress) provisionDatabase.SetPublishedEndpoint(bindAddress, cloneResult.HostPort);
                provisionDatabase.UpdateVersion(version);
                if (provisionStorageConfigId.HasValue)
                {
                    provisionDatabase.StorageConfig = await _context.StorageConfigs
                        .Include(s => s.AccessKeySecret)
                        .Include(s => s.SecretKeySecret)
                        .FirstOrDefaultAsync(s => s.Id == provisionStorageConfigId.Value && s.CompanyId == request.CompanyId, cancellationToken);
                }

                if (provisionEncryptionSecret != null)
                {
                    provisionDatabase.SetBackupEncryptionSecret(provisionEncryptionSecret.Id);
                    provisionDatabase.BackupEncryptionSecret = provisionEncryptionSecret;
                }

                _context.DatabaseInstances.Add(provisionDatabase);

                var provisionCompany = await _context.Companies.FirstOrDefaultAsync(c => c.Id == request.CompanyId, cancellationToken);
                DunckOps.Domain.Entities.BackupPolicy? defaultPolicy = null;
                if (provisionCompany != null)
                {
                    defaultPolicy = DunckOps.Application.Factories.DefaultBackupPolicyFactory.CreateForDatabase(provisionCompany, provisionDatabase);
                    _context.BackupPolicys.Add(defaultPolicy);
                }

                await _context.SaveChangesAsync(cancellationToken);

                if (defaultPolicy != null && defaultPolicy.PitrEnabled)
                {
                    var applyResult = await _orchestrator.ApplyBackupPolicySettingsAsync(provisionDatabase, defaultPolicy, cancellationToken);
                    if (!applyResult.Success)
                    {
                        throw new InvalidOperationException($"Failed to apply initial backup policy settings: {applyResult.Error}");
                    }

                    if (applyResult.Status == "needs_restart")
                    {
                        var restartResult = await _orchestrator.RestartDatabaseContainerAsync(provisionDatabase, cancellationToken);
                        if (!restartResult.Success)
                        {
                            throw new InvalidOperationException($"Failed to restart database container after applying initial backup policy: {restartResult.Error}");
                        }
                    }

                    var verificationResult = await _orchestrator.VerifyPitrWalArchiveAsync(provisionDatabase, cancellationToken);
                    if (!verificationResult.Success)
                    {
                        throw new InvalidOperationException($"Failed to verify PITR WAL archive after applying initial backup policy: {verificationResult.Error}");
                    }

                    var backup = new DunckOps.Domain.Entities.Backup
                    {
                        CompanyId = request.CompanyId,
                        DatabaseInstanceId = provisionDatabase.Id,
                        StorageConfigId = provisionDatabase.StorageConfigId,
                        BackupName = $"InitialPitrBaseBackup_{DateTime.UtcNow:yyyyMMddHHmmss}",
                        Type = DunckOps.Domain.Enums.BackupType.Full,
                        Status = DunckOps.Domain.Enums.JobStatus.Pending,
                        UserId = request.UserId,
                        CorrelationId = Guid.NewGuid(),
                        EncryptionSecretId = provisionDatabase.BackupEncryptionSecretId
                    };

                    _context.Backups.Add(backup);
                    await _context.SaveChangesAsync(cancellationToken);

                    _backgroundJobService.EnqueueBackupJob(backup.Id.ToString(), "full");
                }

                return new DatabaseInstanceDto(
                    Id: provisionDatabase.Id,
                    ProjectId: provisionDatabase.ProjectId,
                    ServerId: provisionDatabase.ServerId,
                    Name: provisionDatabase.Name,
                    Engine: "postgresql",
                    Version: provisionDatabase.Version,
                    Host: provisionDatabase.Host ?? "",
                    Port: provisionDatabase.Port,
                    DatabaseName: provisionDatabase.DatabaseName ?? "",
                    Status: provisionDatabase.Status.ToString().ToLower(),
                    Provider: "docker",
                    StorageConfigId: provisionDatabase.StorageConfigId,
                    IsClone: provisionDatabase.IsClone,
                    IsTemporary: provisionDatabase.IsTemporary,
                    ClonedFromId: provisionDatabase.ClonedFromId,
                    LineageRootId: provisionDatabase.LineageRootId,
                    IsDefaultBranch: provisionDatabase.IsDefaultBranch,
                    IsProtectedBranch: provisionDatabase.IsProtectedBranch,
                    BranchRole: provisionDatabase.BranchRole.ToString().ToLower(),
                    ComputeProfile: provisionDatabase.ComputeProfile.ToString().ToLower(),
                    PromotedFromId: provisionDatabase.PromotedFromId,
                    PromotedAt: provisionDatabase.PromotedAt,
                    CreatedAt: provisionDatabase.CreatedAt,
                    UpdatedAt: provisionDatabase.UpdatedAt,
                    BackupEncryptionEnabled: provisionDatabase.BackupEncryptionSecretId.HasValue
                );
            }
            catch
            {
                if (cloneResult is not null)
                {
                    try
                    {
                        await _dockerRunner.StopAndRemoveContainerAsync(cloneResult.ContainerName, removeVolumes: true, CancellationToken.None);
                    }
                    catch
                    {
                    }

                    try
                    {
                        await _dockerRunner.DeleteVolumeAsync(cloneResult.VolumeName, CancellationToken.None);
                    }
                    catch
                    {
                    }
                }

                throw;
            }
        }

        var connection = ParseConnection(request.ConnectionString, request.Engine);
        var connectionSecret = new Secret
        {
            CompanyId = request.CompanyId,
            Name = $"database-{request.Name}-connection-string",
            EncryptedValue = _encryptionService.Encrypt(request.ConnectionString ?? string.Empty),
            Provider = SecretProvider.Local
        };

        _context.Secrets.Add(connectionSecret);

        var storageConfigId = await ResolveStorageConfigIdAsync(
            request.CompanyId,
            request.ProjectId,
            request.StorageConfigId,
            request.Name,
            cancellationToken);

        Secret? encryptionSecret = null;
        if (request.EnableBackupEncryption == true)
        {
            byte[] keyBytes = new byte[32];
            using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create())
            {
                rng.GetBytes(keyBytes);
            }
            string base64Key = Convert.ToBase64String(keyBytes);

            encryptionSecret = new Secret
            {
                CompanyId = request.CompanyId,
                Name = $"database-{request.Name}-backup-encryption-key",
                EncryptedValue = _encryptionService.Encrypt(base64Key),
                Provider = SecretProvider.Local
            };

            _context.Secrets.Add(encryptionSecret);
            await _context.SaveChangesAsync(cancellationToken);
        }

        var database = DatabaseInstance.Create(
            companyId: request.CompanyId,
            projectId: request.ProjectId,
            name: request.Name,
            provider: Enum.Parse<DatabaseProvider>(request.Provider, true),
            serverId: request.ServerId,
            storageConfigId: storageConfigId,
            connectionSecretId: connectionSecret.Id,
            engine: connection.Engine,
            host: connection.Host,
            port: connection.Port,
            databaseName: connection.DatabaseName
        );
        database.ConnectionSecret = connectionSecret;
        // A database the user registers without a server is reached only over the network (RDS, Cloud SQL, Atlas...): logical dumps, no PITR.
        if (database.Provider == DatabaseProvider.External && request.ServerId == null &&
            database.Engine is DatabaseEngine.Postgresql or DatabaseEngine.Mysql or DatabaseEngine.Mariadb or DatabaseEngine.Mongodb)
            database.MarkLogicalBackupOnly();

        if (encryptionSecret != null)
        {
            database.SetBackupEncryptionSecret(encryptionSecret.Id);
            database.BackupEncryptionSecret = encryptionSecret;
        }

        _context.DatabaseInstances.Add(database);

        var standardCompany = await _context.Companies.FirstOrDefaultAsync(c => c.Id == request.CompanyId, cancellationToken);
        if (standardCompany != null)
        {
            var defaultPolicy = DunckOps.Application.Factories.DefaultBackupPolicyFactory.CreateForDatabase(standardCompany, database);
            _context.BackupPolicys.Add(defaultPolicy);
        }

        await _context.SaveChangesAsync(cancellationToken);

        return new DatabaseInstanceDto(
            Id: database.Id,
            ProjectId: database.ProjectId,
            ServerId: database.ServerId,
            Name: database.Name,
            Engine: database.Engine.ToString().ToLower(),
            Version: database.Version,
            Host: database.Host ?? "",
            Port: database.Port,
            DatabaseName: database.DatabaseName ?? "",
            Status: database.Status.ToString().ToLower(),
            Provider: database.Provider.ToString().ToLower(),
            StorageConfigId: database.StorageConfigId,
            IsClone: database.IsClone,
            IsTemporary: database.IsTemporary,
            ClonedFromId: database.ClonedFromId,
            LineageRootId: database.LineageRootId,
            IsDefaultBranch: database.IsDefaultBranch,
            IsProtectedBranch: database.IsProtectedBranch,
            BranchRole: database.BranchRole.ToString().ToLower(),
            ComputeProfile: database.ComputeProfile.ToString().ToLower(),
            PromotedFromId: database.PromotedFromId,
            PromotedAt: database.PromotedAt,
            CreatedAt: database.CreatedAt,
            UpdatedAt: database.UpdatedAt,
            BackupEncryptionEnabled: database.BackupEncryptionSecretId.HasValue
        );
    }

    private static ParsedConnection ParseConnection(string? connectionString, string? requestedEngine)
    {
        var engine = DatabaseEngineSupport.Resolve(requestedEngine, connectionString);
        var defaultPort = engine switch
        {
            DatabaseEngine.Mongodb => 27017,
            DatabaseEngine.Mysql => 3306,
            DatabaseEngine.Mariadb => 3306,
            DatabaseEngine.Redis => 6379,
            DatabaseEngine.Cassandra => 9042,
            _ => 5432
        };

        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            var trimmed = connectionString.Trim();

            // 1. Tentar parsear como URI (ex: postgresql://, mongodb://)
            if (trimmed.Contains("://") && Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            {
                var databaseName = uri.AbsolutePath.Trim('/');
                return new ParsedConnection(
                    engine,
                    string.IsNullOrWhiteSpace(uri.Host) ? "localhost" : uri.Host,
                    uri.IsDefaultPort ? defaultPort : uri.Port,
                    string.IsNullOrWhiteSpace(databaseName) ? DefaultDatabaseName(engine) : databaseName);
            }

            // 2. Tentar parsear como Connection String chave-valor (ex: Host=localhost;Port=5432)
            try
            {
                var pairs = trimmed
                    .Split(';', StringSplitOptions.RemoveEmptyEntries)
                    .Select(p => p.Split('=', 2))
                    .Where(p => p.Length == 2)
                    .ToDictionary(
                        p => p[0].Trim().ToLowerInvariant(),
                        p => p[1].Trim(),
                        StringComparer.OrdinalIgnoreCase
                    );

                string host = "localhost";
                string? h = null;
                string? s = null;
                string? ds = null;
                string dbName = DefaultDatabaseName(engine);
                int port = defaultPort;

                if (pairs.TryGetValue("host", out h) && !string.IsNullOrWhiteSpace(h))
                {
                    host = h;
                }
                else if (pairs.TryGetValue("server", out s) && !string.IsNullOrWhiteSpace(s))
                {
                    var sepIdx = s.IndexOfAny(new[] { ',', ':' });
                    if (sepIdx >= 0)
                    {
                        if (int.TryParse(s[(sepIdx + 1)..], out var parsedServerPort))
                            port = parsedServerPort;
                        host = s[..sepIdx].Trim();
                    }
                    else
                    {
                        host = s.Trim();
                    }
                }
                else if (pairs.TryGetValue("contact points", out var cp) && !string.IsNullOrWhiteSpace(cp))
                {
                    host = cp.Split(',')[0].Trim();
                }
                else if (pairs.TryGetValue("data source", out ds) && !string.IsNullOrWhiteSpace(ds))
                {
                    var cleanDs = ds.Trim().TrimStart('/', '/');
                    var slashIdx = cleanDs.IndexOf('/');
                    if (slashIdx >= 0)
                    {
                        dbName = cleanDs[(slashIdx + 1)..].Trim();
                        cleanDs = cleanDs[..slashIdx].Trim();
                    }
                    var colonIdx = cleanDs.IndexOf(':');
                    if (colonIdx >= 0)
                    {
                        if (int.TryParse(cleanDs[(colonIdx + 1)..], out var parsedDsPort))
                            port = parsedDsPort;
                        host = cleanDs[..colonIdx].Trim();
                    }
                    else
                    {
                        host = cleanDs.Trim();
                    }
                }

                if (pairs.TryGetValue("port", out var pStr) && int.TryParse(pStr, out var parsedPort))
                {
                    port = parsedPort;
                }
                string? db = null;
                string? db2 = null;
                string? ic = null;
                string? sn = null;
                string? sn2 = null;
                string? sid = null;
                if (pairs.TryGetValue("default keyspace", out var keyspace) && !string.IsNullOrWhiteSpace(keyspace))
                {
                    dbName = keyspace;
                }
                else if (pairs.TryGetValue("database", out db) && !string.IsNullOrWhiteSpace(db))
                {
                    dbName = db;
                }
                else if (pairs.TryGetValue("db", out db2) && !string.IsNullOrWhiteSpace(db2))
                {
                    dbName = db2;
                }
                else if (pairs.TryGetValue("initial catalog", out ic) && !string.IsNullOrWhiteSpace(ic))
                {
                    dbName = ic;
                }
                else if (pairs.TryGetValue("service_name", out sn) && !string.IsNullOrWhiteSpace(sn))
                {
                    dbName = sn;
                }
                else if (pairs.TryGetValue("service name", out sn2) && !string.IsNullOrWhiteSpace(sn2))
                {
                    dbName = sn2;
                }
                else if (pairs.TryGetValue("sid", out sid) && !string.IsNullOrWhiteSpace(sid))
                {
                    dbName = sid;
                }

                return new ParsedConnection(engine, host, port, dbName);
            }
            catch
            {
                // Ignora falhas de parseamento manual e cai no default
            }
        }

        return new ParsedConnection(engine, "localhost", defaultPort, DefaultDatabaseName(engine));
    }

    private static string DefaultDatabaseName(DatabaseEngine engine) => engine switch
    {
        DatabaseEngine.Mongodb => "admin",
        DatabaseEngine.Redis => "0",
        // Never default to a system keyspace for user data.
        DatabaseEngine.Cassandra => "",
        DatabaseEngine.Mysql or DatabaseEngine.Mariadb => "mysql",
        DatabaseEngine.Postgresql => "postgres",
        _ => "default"
    };

    private record ParsedConnection(DatabaseEngine Engine, string Host, int Port, string DatabaseName);

    internal static string CassandraKeyspaceName(string name)
    {
        var chars = name.Trim().ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_').ToArray();
        var keyspace = new string(chars).Trim('_');
        if (keyspace.Length == 0 || !char.IsAsciiLetter(keyspace[0])) keyspace = "ks_" + keyspace;
        if (keyspace.StartsWith("system", StringComparison.Ordinal)) keyspace = "ks_" + keyspace;
        return keyspace.Length > 48 ? keyspace[..48].TrimEnd('_') : keyspace;
    }

    private async Task<Guid?> ResolveStorageConfigIdAsync(
        Guid companyId,
        Guid projectId,
        Guid? requestedStorageConfigId,
        string databaseName,
        CancellationToken cancellationToken)
    {
        if (requestedStorageConfigId.HasValue)
        {
            return requestedStorageConfigId;
        }

        var existingStorageId = await _context.StorageConfigs
            .Where(s => s.CompanyId == companyId && s.ProjectId == projectId && s.IsActive)
            // The form's default option is the project's automatic storage (bundled MinIO or local disk): honour it first.
            .OrderByDescending(s => (s.Provider == StorageProvider.Minio && s.Name == StorageFallbackHelper.BundledMinioName)
                || (s.Provider == StorageProvider.Local && s.Name == StorageFallbackHelper.DefaultLocalDiskName))
            .ThenByDescending(s => s.LastTestedAt.HasValue)
            .ThenByDescending(s => s.LastTestedAt)
            .ThenByDescending(s => s.CreatedAt)
            .Select(s => (Guid?)s.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (existingStorageId.HasValue || !StorageFallbackHelper.IsLocalEnvironmentEnabled(_configuration))
        {
            return existingStorageId;
        }

        var fallbackStorage = StorageFallbackHelper.GetDefaultStorage(
            companyId,
            projectId,
            databaseName,
            _configuration,
            _encryptionService);

        _context.Secrets.Add(fallbackStorage.AccessKeySecret);
        _context.Secrets.Add(fallbackStorage.SecretKeySecret);
        _context.StorageConfigs.Add(fallbackStorage);
        await _context.SaveChangesAsync(cancellationToken);

        return fallbackStorage.Id;
    }

    private async Task<IReadOnlyDictionary<string, string>> BuildBackupRuntimeEnvironmentAsync(
        Guid companyId,
        Guid projectId,
        Guid? storageConfigId,
        string databaseName,
        string postgresVersion,
        string username,
        string password,
        CancellationToken cancellationToken)
    {
        var env = new Dictionary<string, string>
        {
            ["PGHOST"] = "localhost",
            ["PGPORT"] = "5432",
            ["PGDATABASE"] = "postgres",
            ["PGUSER"] = username,
            ["PGPASSWORD"] = password,
            ["POSTGRES_VERSION"] = postgresVersion,
            ["PITR_SOURCE_CONTAINER"] = databaseName
        };

        if (!storageConfigId.HasValue)
        {
            return env;
        }

        var storage = await _context.StorageConfigs
            .Include(s => s.AccessKeySecret)
            .Include(s => s.SecretKeySecret)
            .FirstOrDefaultAsync(s => s.Id == storageConfigId.Value && s.CompanyId == companyId, cancellationToken);

        if (storage is null)
        {
            return env;
        }

        if (storage.Provider == StorageProvider.Local)
        {
            env["WALG_FILE_PREFIX"] = WalGStoragePaths.FilePrefix(storage.Prefix, databaseName);
            return env;
        }
        if (WalGStorageEnvironment.IsNonS3Remote(storage))
        {
            foreach (var (key, value) in WalGStorageEnvironment.Build(storage, WalGStoragePaths.RelativePrefix(storage.Prefix, databaseName), _encryptionService.Decrypt))
                env[key] = value;
            return env;
        }

        var prefixS3 = storage.Prefix?.Trim('/') ?? string.Empty;
        var folderS3 = databaseName;
        var fullPrefixS3 = string.IsNullOrEmpty(prefixS3) ? folderS3 : $"{prefixS3}/{folderS3}";
        env["WALG_S3_PREFIX"] = $"s3://{storage.Bucket}/{fullPrefixS3}";
        if (storage.AccessKeySecret != null)
        {
            env["AWS_ACCESS_KEY_ID"] = _encryptionService.Decrypt(storage.AccessKeySecret.EncryptedValue);
        }
        if (storage.SecretKeySecret != null)
        {
            env["AWS_SECRET_ACCESS_KEY"] = _encryptionService.Decrypt(storage.SecretKeySecret.EncryptedValue);
        }
        env["AWS_REGION"] = storage.Region ?? "auto";
        env["AWS_ENDPOINT"] = DunckOps.Application.Common.Helpers.StorageFallbackHelper.ResolveRuntimeStorageEndpoint(storage.Endpoint, _configuration);
        env["AWS_S3_FORCE_PATH_STYLE"] = "true";

        return env;
    }

    private static string ShellQuote(string value)
    {
        if (value == null) return "''";
        return "'" + value.Replace("'", "'\\''") + "'";
    }

    private record ConnectionCredentials(string Host, int Port, string Username, string Password, string DatabaseName);

    private static ConnectionCredentials ExtractCredentials(string connectionString)
    {
        var trimmed = connectionString.Trim();
        string host = "localhost";
        int port = 5432;
        string username = "postgres";
        string password = "";
        string databaseName = "postgres";

        if (trimmed.Contains("://") && Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            host = string.IsNullOrWhiteSpace(uri.Host) ? "localhost" : uri.Host;
            port = uri.IsDefaultPort ? 5432 : uri.Port;
            databaseName = uri.AbsolutePath.Trim('/');
            if (string.IsNullOrEmpty(databaseName))
            {
                databaseName = "postgres";
            }

            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                var parts = uri.UserInfo.Split(':', 2);
                username = Uri.UnescapeDataString(parts[0]);
                if (parts.Length > 1)
                {
                    password = Uri.UnescapeDataString(parts[1]);
                }
            }
        }
        else
        {
            var pairs = trimmed
                .Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Split('=', 2))
                .Where(p => p.Length == 2)
                .ToDictionary(
                    p => p[0].Trim().ToLowerInvariant(),
                    p => p[1].Trim(),
                    StringComparer.OrdinalIgnoreCase
                );

            if (pairs.TryGetValue("host", out var h) || pairs.TryGetValue("server", out h) || pairs.TryGetValue("data source", out h))
            {
                host = h;
            }

            if (pairs.TryGetValue("port", out var pStr) && int.TryParse(pStr, out var parsedPort))
            {
                port = parsedPort;
            }

            if (pairs.TryGetValue("database", out var db) || pairs.TryGetValue("db", out db) || pairs.TryGetValue("initial catalog", out db))
            {
                databaseName = db;
            }

            if (pairs.TryGetValue("username", out var u) || pairs.TryGetValue("user id", out u) || pairs.TryGetValue("user", out u))
            {
                username = u;
            }

            if (pairs.TryGetValue("password", out var pwd) || pairs.TryGetValue("pwd", out pwd))
            {
                password = pwd;
            }
        }

        return new ConnectionCredentials(host, port, username, password, databaseName);
    }
}
