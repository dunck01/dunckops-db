namespace DunckOps.Application.Interfaces;

// Engine-managed evidence is independent of PostgreSQL backup policies and WAL metrics.
// Other engines can implement this projection without changing the detail/timeline contracts.
public sealed record EnginePitrEvidence(
    Guid? SnapshotId, DateTime? SnapshotCompletedAtUtc, Guid? CollectionId,
    string ChainState, string? Code, DateTime? CoverageEndUtc, int SealedSegmentCount,
    string? ProtectionPhase)
{
    public Guid? CollectionSnapshotId { get; init; }
    public DateTime? CollectionSnapshotCompletedAtUtc { get; init; }
    // Windows of earlier, terminated chains (e.g. ended by a DDL) that are still restorable.
    public IReadOnlyList<EnginePitrWindow>? PreviousWindows { get; init; }
}

// Exclusive UTC cut: instants after StartUtc and up to EndUtc.
public sealed record EnginePitrWindow(Guid CollectionId, Guid SnapshotId, DateTime StartUtc, DateTime EndUtc);

public interface IEnginePitrReader
{
    Task<EnginePitrEvidence> ReadAsync(Guid companyId, Guid databaseId, CancellationToken ct);
    Task<IReadOnlyList<EnginePitrWindow>> ReadClosedWindowsAsync(Guid companyId, Guid databaseId, Guid? currentCollectionId, CancellationToken ct);
}
