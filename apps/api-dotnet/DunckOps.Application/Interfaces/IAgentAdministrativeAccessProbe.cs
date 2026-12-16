namespace DunckOps.Application.Interfaces;

public enum AgentAdministrativeAccessStatus { Unavailable, AdditionalAccessRequired, Ready }

// The transport chooses only fixed commands. Usernames never become shell input.
public sealed record AgentAdministrativeExecution(string User, bool UseSudo)
{
    public bool IsValid => (User == "root" && !UseSudo) || (User == "db-pitr-agent" && UseSudo);
    public string ShellCommand => UseSudo ? "/usr/bin/sudo -n -u root -- /bin/bash -s" : "/bin/bash -s";
}

public interface IAgentAdministrativeAccessProbe
{
    // Read-only privilege check: no files, packages, groups, containers or sudoers changes.
    Task<AgentAdministrativeAccessStatus> CheckAsync(string host, int port, string user, string? privateKey,
        string fingerprint, CancellationToken cancellationToken, string? password = null);
}
