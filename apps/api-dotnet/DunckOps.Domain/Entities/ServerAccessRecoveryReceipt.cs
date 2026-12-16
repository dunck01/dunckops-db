namespace DunckOps.Domain.Entities;

// Export identity is the idempotency identity. No passphrase, root or cleartext credential is stored.
public sealed class ServerAccessRecoveryReceipt : Entity
{
    public Guid CompanyId { get; set; }
    public Guid ServerId { get; set; }
    public Guid RequestedByUserId { get; set; }
    public string PackageSha256 { get; set; } = "";
    public string State { get; set; } = "prepared";
    public long Revision { get; set; }
    public long? GuardedRevision { get; set; }
    public Guid? PreviousOwnerUserId { get; set; }
}
