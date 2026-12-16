namespace DunckOps.Domain.Entities;

// A time-bounded observation, not an authorization or a change to the administrative binding.
public sealed class ServerConnectionObservation : Entity
{
    public Guid CompanyId { get; private set; }
    public Guid ServerId { get; private set; }
    public string SnapshotHash { get; private set; } = "";
    public string Code { get; private set; } = "";
    public string Layer { get; private set; } = "";
    public DateTime ValidUntilUtc { get; private set; }
    private ServerConnectionObservation() { }
    public static ServerConnectionObservation Record(Guid company, Guid server, string snapshot, string code, string layer) =>
        new() { CompanyId = company, ServerId = server, SnapshotHash = snapshot, Code = code, Layer = layer,
            ValidUntilUtc = DateTime.UtcNow.AddSeconds(60) };
}
