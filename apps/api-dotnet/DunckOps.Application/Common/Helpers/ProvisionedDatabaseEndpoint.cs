using System.Net;
using System.Text.RegularExpressions;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using Microsoft.Extensions.Configuration;

namespace DunckOps.Application.Common.Helpers;

public static class ProvisionedDatabaseEndpoint
{
    public static bool RunningInContainer => string.Equals(
        System.Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER"), "true", StringComparison.OrdinalIgnoreCase);

    // A database on a server with a dedicated agent listens on that server's loopback: no direct control-plane connection.
    public static void RejectRemoteDirectConnection(DatabaseInstance database)
    {
        if (database.Provider == DatabaseProvider.RemoteAgent)
            throw new BusinessException(LocalizedText.Select(
                "Este banco fica num servidor remoto e só é acessado pelo agente desse servidor. Cliente SQL, métricas e teste de conexão direta não estão disponíveis; backup, PITR e verificação continuam.",
                "This database is on a remote server and is reached only through that server's agent. SQL client, metrics and direct connection tests are unavailable; backup, PITR and verification keep working."),
                "database.remote_direct_connection_unavailable");
    }

    public static (string Host, int Port)? RegisteredInternal(DatabaseInstance database)
    {
        if (!RunningInContainer || database.Provider != DatabaseProvider.Docker
            || database.Engine == DatabaseEngine.Postgresql || string.IsNullOrWhiteSpace(database.ContainerId)
            || !string.Equals(System.Environment.GetEnvironmentVariable("ENGINE_PROVISIONING_API_SHARED_NETWORK"), "true", StringComparison.OrdinalIgnoreCase)) return null;
        if (!Regex.IsMatch(database.ContainerId, "^[a-f0-9]{64}$"))
            throw new BusinessException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Identidade Docker registrada inválida.", "Invalid registered Docker identity."), "provisioning.invalid_container_identity");
        var port = database.Engine switch
        {
            DatabaseEngine.Mysql or DatabaseEngine.Mariadb => 3306,
            DatabaseEngine.Mongodb => 27017,
            DatabaseEngine.Cassandra => 9042,
            _ => throw new BusinessException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Endpoint Docker desta engine não suportado.", "Docker endpoint for this engine is not supported."))
        };
        // Docker's automatic short-ID DNS alias is immutable, unlike the application's display name.
        return (database.ContainerId[..12], port);
    }

    /// <summary>
    /// Internal Docker name of a managed PostgreSQL container, when this process shares its network. The published host
    /// port is not a safe route from a container: a host firewall (ufw) drops it. Null = keep the registered address.
    /// </summary>
    public static string? PostgresContainerHost(DatabaseInstance database)
    {
        if (!RunningInContainer || database.Engine != DatabaseEngine.Postgresql
            || database.Provider is not (DatabaseProvider.Docker or DatabaseProvider.DockerClone)
            || string.IsNullOrWhiteSpace(database.ContainerId)) return null;
        var candidate = database.ResolveContainerDnsName();
        try { return Dns.GetHostAddresses(candidate).Length > 0 ? candidate : null; }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or ArgumentException) { return null; }
    }

    public static (string Host, int Port) ForCreation(DockerEngineContainerResult result, IConfiguration configuration)
    {
        if (!Regex.IsMatch(result.ContainerId, "^[a-f0-9]{64}$")
            || !Regex.IsMatch(result.ContainerName, "^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,62}$"))
            throw new BusinessException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Agente não confirmou identidade Docker válida.", "Agent did not confirm a valid Docker identity."), "provisioning.invalid_container_identity");
        var internalPort = result.Engine switch
        {
            "mysql" or "mariadb" => 3306, "mongodb" => 27017, "cassandra" => 9042,
            _ => throw new BusinessException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Engine Docker não suportada.", "Docker engine not supported."))
        };
        if (result.InternalPort != internalPort)
            throw new BusinessException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Porta interna não confirmada pelo agente.", "Internal port not confirmed by the agent."), "provisioning.invalid_internal_endpoint");
        if (RunningInContainer && string.Equals(System.Environment.GetEnvironmentVariable("ENGINE_PROVISIONING_API_SHARED_NETWORK"), "true", StringComparison.OrdinalIgnoreCase))
            return (result.ContainerId[..12], internalPort);
        if (!Uri.TryCreate(configuration["DOCKER_AGENT_URL"] ?? "http://docker-agent:8080", UriKind.Absolute, out var agent)
            || agent.Scheme is not ("http" or "https") || agent.UserInfo.Length != 0
            || agent.Query.Length != 0 || agent.Fragment.Length != 0)
            throw new BusinessException(DunckOps.Application.Common.Helpers.LocalizedText.Select("DOCKER_AGENT_URL inválida.", "Invalid DOCKER_AGENT_URL."), "provisioning.invalid_agent_endpoint");
        if (!IPAddress.TryParse(result.BindAddress, out var binding))
            throw new BusinessException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Agente não confirmou endereço de publicação. Atualize o agente.", "Agent did not confirm the publication address. Update the agent."), "provisioning.bind_proof_required");
        var localAgent = agent.IsLoopback || string.Equals(agent.Host, "docker-agent", StringComparison.OrdinalIgnoreCase);
        if (IPAddress.IsLoopback(binding) && !localAgent)
            throw new BusinessException("Agente remoto publica somente em loopback. Configure ENGINE_PROVISIONING_BIND_ADDRESS acessivel e DOCKER_AGENT_EXTERNAL_HOST, ou execute API/Worker na mesma rede Docker.",
                "provisioning.remote_loopback_unreachable");
        var host = configuration["DOCKER_AGENT_EXTERNAL_HOST"]?.Trim();
        if (string.IsNullOrWhiteSpace(host))
        {
            if (string.Equals(agent.Host, "docker-agent", StringComparison.OrdinalIgnoreCase) || agent.IsLoopback)
                host = IPAddress.IsLoopback(binding) ? binding.ToString() : "127.0.0.1";
            else
                host = agent.Host;
        }
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown || result.HostPort is < 1 or > 65535)
            throw new BusinessException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Endpoint externo Docker inválido.", "Invalid external Docker endpoint."), "provisioning.invalid_external_endpoint");
        return (host, result.HostPort);
    }
}
