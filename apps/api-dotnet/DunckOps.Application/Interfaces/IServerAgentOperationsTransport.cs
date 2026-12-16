using System.Text.Json.Serialization;

namespace DunckOps.Application.Interfaces;

public sealed record ServerSshAccess(string Host, int Port, string User, string Fingerprint,
    [property: JsonIgnore] string? PrivateKey, [property: JsonIgnore] string? Password = null, bool UseSudo = false)
{
    public override string ToString() => nameof(ServerSshAccess);
}
public sealed record ServerConnectionProbe(string Code, string Layer);
public sealed record ApprovedAgentRelease(string Image, string Version, bool AllowRegistryDownload, int ProtocolVersion = 1,
    string ApprovalKind = "manual", string? Architecture = null, DateTime? ExpiresAtUtc = null,
    string? ArchiveSha256 = null, long? ArchiveBytes = null, long? ExpandedBytes = null);

public interface IServerAgentOperationsTransport
{
    ApprovedAgentRelease? ApprovedRelease { get; }
    Task<ServerConnectionProbe> DiagnoseAsync(ServerSshAccess access, CancellationToken ct);
    Task<bool> VerifyRunningReleaseAsync(ServerSshAccess serviceAccess, Guid bindingId, ApprovedAgentRelease release, CancellationToken ct);
    // A mutating image import requires its own persisted workflow intent. observeOnly never pulls.
    Task<string> PrepareImageAsync(ServerSshAccess access, Guid bindingId, Guid agentId, Guid operationId,
        ApprovedAgentRelease release, bool observeOnly, CancellationToken ct);
    Task<string> ObservePreparationAsync(ServerSshAccess access, Guid bindingId, Guid agentId, Guid attemptId,
        string expectedAgentCredential, string? image, string? version, CancellationToken ct);
    Task<string> MaintainAsync(ServerSshAccess access, Guid bindingId, Guid agentId, Guid attemptId, Guid operationId,
        string action, string? input, ApprovedAgentRelease? release, bool observeOnly, CancellationToken ct, bool requireGate = false, Guid? previousUpdateId = null);
    Task<string> MaintenanceGateAsync(ServerSshAccess service, string agentKey, Guid companyId, Guid serverId, Guid bindingId,
        Guid agentId, Guid attemptId, Guid operationId, long revision, string action, CancellationToken ct);
}
