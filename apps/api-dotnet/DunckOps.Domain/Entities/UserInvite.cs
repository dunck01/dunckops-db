using System;

namespace DunckOps.Domain.Entities;

public class UserInvite : Entity
{
    public Guid CompanyId { get; set; }
    public Company Company { get; set; }
    public string Email { get; set; }
    public string Name { get; set; }
    public string TokenHash { get; set; }
    public Enums.CompanyRole Role { get; set; }
    public string? DatabaseAccessJson { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? AcceptedAt { get; set; }
    public Guid InvitedByUserId { get; set; }
    public User InvitedByUser { get; set; }

    public bool IsExpired() => DateTime.UtcNow > ExpiresAt;
    public bool IsAccepted() => AcceptedAt.HasValue;
}
