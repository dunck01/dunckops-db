namespace DunckOps.Domain.Enums;

public enum DatabaseProvider
{
    Docker,
    External,
    DockerClone,
    // Native engine container on a server with a dedicated agent: reached only through that agent's tunnel.
    RemoteAgent,
}
