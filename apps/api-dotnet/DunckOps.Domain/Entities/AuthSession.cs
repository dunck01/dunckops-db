using System;
using System.Collections.Generic;

namespace DunckOps.Domain.Entities;

public class AuthSession : Entity
{
    public Guid UserId { get; set; }
    public Guid CompanyId { get; set; }
    public Guid MemberId { get; set; }
    public string RefreshTokenHash { get; set; }
    public string? UserAgent { get; set; }
    public string? IpAddress { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public Guid? RotatedFromId { get; set; }
    public User User { get; set; }
    public Company Company { get; set; }
    public CompanyMember Member { get; set; }
    public AuthSession? RotatedFrom { get; set; }
    public ICollection<AuthSession> Rotations { get; set; } = new List<AuthSession>();
}
