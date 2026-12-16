using System;
using System.Collections.Generic;

namespace DunckOps.Domain.Entities;

public class DatabaseAccess : Entity
{
    public Guid CompanyId { get; set; }
    public Guid UserId { get; set; }
    public Guid DatabaseInstanceId { get; set; }
    public string Permissions { get; set; }
    public Company Company { get; set; }
    public User User { get; set; }
    public DatabaseInstance DatabaseInstance { get; set; }
}
