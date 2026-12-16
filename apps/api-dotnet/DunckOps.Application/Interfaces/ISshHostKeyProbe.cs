namespace DunckOps.Application.Interfaces;

public interface ISshHostKeyProbe
{
    Task<SshHostKeyProbeResult> ProbeAsync(string host, int port, CancellationToken cancellationToken);
}

public sealed record SshHostKeyProbeResult(string Code, string? Fingerprint = null);
