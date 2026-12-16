using System.Text.Json;
using System.Text.Json.Serialization;

namespace DunckOps.Application.Interfaces;

public interface IPhysicalSnapshotRunner
{
    bool Enabled { get; }
    Task<bool> ConfirmLocalAbsenceAsync(Guid companyId, Guid snapshotId, CancellationToken cancellationToken);
    Task<PhysicalSnapshotResult> PrepareAsync(PhysicalSnapshotAgentRequest request, CancellationToken cancellationToken);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class PhysicalSnapshotInput
{
    public string Engine { get; init; } = string.Empty;
    public string SourceContainer { get; init; } = string.Empty;
    public string Username { get; init; } = string.Empty;
    public string Password { get; init; } = null!;
    public bool AllowBriefLocks { get; init; }
    public override string ToString() => nameof(PhysicalSnapshotInput);
}

public sealed class PhysicalSnapshotAgentRequest
{
    public required Guid CompanyId { get; init; }
    public required Guid SnapshotId { get; init; }
    public required string Engine { get; init; }
    public required string SourceContainer { get; init; }
    public required string Username { get; init; }
    public required string Password { get; init; }
    public bool AllowBriefLocks { get; init; }
    [JsonIgnore]
    public ServerAgentExecutionTarget? Target { get; init; }
    public override string ToString() => nameof(PhysicalSnapshotAgentRequest);
}

/// <summary>Manual experimental local instance snapshot, not restore-validated, encrypted or PITR-ready.</summary>
public sealed class PhysicalSnapshotResult
{
    public Guid SnapshotId { get; init; }
    public string Engine { get; init; } = string.Empty;
    public string State { get; init; } = string.Empty;
    public string Scope { get; init; } = string.Empty;
    public string RelativePath { get; init; } = string.Empty;
    public string ManifestSha256 { get; init; } = string.Empty;
    public JsonElement Manifest { get; init; }
    public override string ToString() => nameof(PhysicalSnapshotResult);
}
