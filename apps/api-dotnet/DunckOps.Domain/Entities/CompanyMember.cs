using System;
using System.Collections.Generic;

namespace DunckOps.Domain.Entities;

public class CompanyMember : Entity
{
    public Guid CompanyId { get; set; }
    public Guid UserId { get; set; }
    public Enums.CompanyRole Role { get; set; }
    public Enums.AccessScope AccessScope { get; set; }
    public Company Company { get; set; }
    public User User { get; set; }
    public ICollection<AuthSession> AuthSessions { get; set; } = new List<AuthSession>();
}
