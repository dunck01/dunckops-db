using System.Text.Json.Serialization;

namespace DunckOps.Application.Interfaces;

public sealed record ServerAccessRecoveryResult(string State, Guid ServerId, int Records = 0, string? ActiveKeyId = null,
    [property: JsonIgnore] byte[]? Download = null);
public interface IServerAccessRecovery
{
    Task<ServerAccessRecoveryResult> ExportAsync(Guid company, Guid server, string passphrase, CancellationToken ct);
    Task<ServerAccessRecoveryResult> RestoreAsync(Guid company, Guid user, string package, string passphrase, bool apply, CancellationToken ct,
        string? rootPrivateKey = null, string? rootPassword = null);
    Task<ServerAccessRecoveryResult> RewrapAsync(Guid company, CancellationToken ct);
}
