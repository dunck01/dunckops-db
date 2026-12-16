using DunckOps.Application.Interfaces;
using DunckOps.Application.Common.Notifications;
using DunckOps.Application.Services;
using DunckOps.Infrastructure.Services;
using DunckOps.Application.Interfaces.Adapters;
using DunckOps.Infrastructure.Adapters;
using DunckOps.Infrastructure.Runners;
using DunckOps.Application.Common.Observability;
using Microsoft.Extensions.DependencyInjection;

namespace DunckOps.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services)
    {
        services.AddScoped<IBackgroundJobService, BackgroundJobService>();
        services.AddScoped<IApplicationDbContext>(provider => provider.GetRequiredService<Data.ApplicationDbContext>());
        services.AddScoped<IServerBootstrapDbContext>(provider => provider.GetRequiredService<Data.ApplicationDbContext>());
        services.AddScoped<IServerAgentDbContext>(provider => provider.GetRequiredService<Data.ApplicationDbContext>());

        services.AddSingleton<DunckOpsMetrics>();
        services.AddSingleton<IEncryptionService, EncryptionService>();
        services.AddSingleton<IEncryptionKeyRotation>(p => (IEncryptionKeyRotation)p.GetRequiredService<IEncryptionService>());
        services.AddScoped<ITokenService, TokenService>();
        Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddScoped<IApiKeyScope, NoApiKeyScope>(services);
        services.AddScoped<IAuthorizationService, AuthorizationService>();
        services.AddScoped<IDockerAgentRunner, DockerAgentRunner>();
        services.AddScoped<ISshRunner, SshRunner>();
        services.AddScoped<IServerAgentIdentityProbe, ServerAgentIdentityProbe>();
        services.AddScoped<IServerAgentPreparationPreflight, ServerAgentPreparationPreflight>();
        services.AddScoped<IAgentAdministrativeAccessProbe, AgentAdministrativeAccessProbe>();
        services.AddScoped<IServerRuntimeInstaller, ServerRuntimeInstaller>();
        services.AddScoped<IAgentPreparationLedger, AgentPreparationLedger>();
        services.AddScoped<IAgentPreparationCredentialStager, AgentPreparationCredentialStager>();
        services.AddScoped<IAgentContainerLauncher, AgentContainerLauncher>();
        services.AddScoped<IServerAgentOperationsTransport, ServerAgentOperationsTransport>();
        services.AddScoped<ServerAgentWorkflowService>();
        services.AddScoped<IServerAccessRecovery, ServerAccessRecovery>();
        services.AddScoped<IAgentArtifactStore, AgentArtifactStore>();
        services.AddScoped<IServerAgentTunnelClient, ServerAgentTunnelClient>();
        services.AddScoped<IRemoteEngineProvisioner, RemoteEngineProvisioner>();
        services.AddScoped<LogicalBackupService>();
        services.AddScoped<DunckOps.Application.Commands.ControlPlane.ILogicalBackupService>(sp => sp.GetRequiredService<LogicalBackupService>());
        services.AddScoped<IRemotePostgresProvisioner, RemotePostgresProvisioner>();
        services.AddScoped<IRemotePostgresBackupRunner, RemotePostgresBackupRunner>();
        services.AddScoped<RemotePostgresBackupExecutor>();
        services.AddScoped<DunckOps.Application.Commands.ControlPlane.IRemotePostgresBackupReconciler>(p => p.GetRequiredService<RemotePostgresBackupExecutor>());
        services.AddScoped<IRemotePostgresRestoreRunner, RemotePostgresRestoreRunner>();
        services.AddScoped<IRemotePostgresSeeder, RemotePostgresSeeder>();
        services.AddScoped<IRemotePostgresWalRunner, RemotePostgresWalRunner>();
        services.AddScoped<RemotePostgresArchiveStore>();
        services.AddScoped<RemotePostgresRecoveryExecutor>();
        services.AddScoped<DunckOps.Application.Commands.ControlPlane.IRemotePostgresRecoveryReconciler>(p => p.GetRequiredService<RemotePostgresRecoveryExecutor>());
        services.AddScoped<RemotePostgresProtectionExecutor>();
        services.AddScoped<IRemotePostgresProtectionReconciler>(p => p.GetRequiredService<RemotePostgresProtectionExecutor>());
        services.AddScoped<RemotePostgresRestoreExecutor>();
        services.AddScoped<DunckOps.Application.Commands.ControlPlane.IRemotePostgresRestoreReconciler>(p => p.GetRequiredService<RemotePostgresRestoreExecutor>());
        services.AddScoped<ISshHostKeyProbe, SshHostKeyProbe>();
        services.AddScoped<ILocalCommandRunner, LocalCommandRunner>();
        services.AddScoped<ILocalEnvironmentProbe, LocalEnvironmentProbe>();
        services.AddScoped<IControlPlaneOrchestrator, ControlPlaneOrchestrator>();
        services.AddScoped<IDatabaseMetricReader, DatabaseMetricReader>();
        services.AddScoped<IStorageUsageCalculator, S3StorageUsageCalculator>();
        services.AddScoped<INotificationService, LoggingNotificationService>();
        services.AddScoped<IErrorNotificationService, LoggingErrorNotificationService>();
        services.AddScoped<IAlertNotificationService, AlertNotificationService>();
        services.AddScoped<IJobLogPublisher, LoggingJobLogPublisher>();
        services.AddScoped<IMonitoringPublisher>(provider =>
        {
            var configuration = provider.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>();
            var apiUrl = configuration["MONITORING_EVENTS_API_URL"] ??
                (string.Equals(configuration["DOTNET_RUNNING_IN_CONTAINER"], "true", StringComparison.OrdinalIgnoreCase)
                    ? "http://api:8080"
                    : "http://localhost:5000");
            var sharedSecret = configuration["MONITORING_EVENTS_SHARED_SECRET"] ?? configuration["Jwt:Key"];

            return !string.IsNullOrWhiteSpace(apiUrl) && !string.IsNullOrWhiteSpace(sharedSecret)
                ? provider.GetRequiredService<HttpMonitoringPublisher>()
                : provider.GetRequiredService<NoOpMonitoringPublisher>();
        });
        services.AddScoped<NoOpMonitoringPublisher>();
        services.AddScoped<HttpMonitoringPublisher>();
        services.AddScoped<IPitrGapService, PitrGapService>();
        services.AddScoped<IReplicationService, ReplicationService>();
        services.AddScoped<IStorageMigrationService, StorageMigrationService>();
        services.AddScoped<IBackupIntegrityService, BackupIntegrityService>();
        services.AddScoped<PostgresNativeEvidenceCollector>();
        services.AddScoped<IStorageService, StorageService>();
        services.AddHttpClient();
        services.AddHttpClient("mattermost", client => client.Timeout = TimeSpan.FromSeconds(15))
            .RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                ConnectCallback = async (connection, ct) =>
                {
                    var address = System.Net.IPAddress.Parse(await ServerSshDestinationPolicy.ResolveAsync(connection.DnsEndPoint.Host, ct));
                    if (System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().SelectMany(n => n.GetIPProperties().UnicastAddresses)
                        .Any(a => a.Address.Equals(address))) throw new System.Security.SecurityException("Local destination.");
                    var socket = new System.Net.Sockets.Socket(address.AddressFamily, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
                    try
                    {
                        await socket.ConnectAsync(address, connection.DnsEndPoint.Port, ct);
                        return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
                    }
                    catch { socket.Dispose(); throw; }
                }
            });
        services.AddHttpClient<IEngineProvisioningCapabilities, EngineProvisioningCapabilities>()
            .ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.HttpClientHandler { AllowAutoRedirect = false })
            .RemoveAllLoggers();
        services.AddHttpClient<IEngineOperationRunner, EngineOperationRunner>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.HttpClientHandler { AllowAutoRedirect = false })
            .RemoveAllLoggers();
        services.AddHttpClient<IPhysicalSnapshotRunner, PhysicalSnapshotRunner>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.HttpClientHandler { AllowAutoRedirect = false })
            .RemoveAllLoggers();
        services.AddScoped<IIdentityProvisioningTransaction, DunckOps.Infrastructure.Data.IdentityProvisioningTransaction>();

        // Multi-Engine Adapters
        services.AddScoped<MySqlConnectionDiagnostic>();
        services.AddScoped<IEnginePreflight, EnginePreflight>();
        services.AddScoped<IMySqlConnectionDiagnostic, EngineConnectionDiagnostic>();
        services.AddScoped<IDatabaseEngineAdapter, PostgreSqlAdapter>();
        services.AddScoped<IDatabaseEngineAdapter, MongoDbAdapter>();
        services.AddScoped<IDatabaseEngineAdapter, MySqlAdapter>();
        services.AddScoped<IDatabaseEngineAdapter, MariaDbAdapter>();
        services.AddScoped<IDatabaseEngineAdapter, RedisAdapter>();
        services.AddScoped<IDatabaseEngineAdapter, CassandraAdapter>();
        services.AddScoped<IEngineAdapterRegistry, EngineAdapterRegistry>();

        return services;
    }
}
