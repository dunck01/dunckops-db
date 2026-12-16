using System;
using System.Collections.Generic;

namespace DunckOps.Domain.Entities;

public class Secret : Entity
{
    public Guid? CompanyId { get; set; }
    public string Name { get; set; }
    public string EncryptedValue { get; set; }
    public Enums.SecretProvider Provider { get; set; }

    public void UpdateValue(string newValue)
    {
        EncryptedValue = newValue;
        MarkAsUpdated();
    }
    public Company? Company { get; set; }
    public ICollection<DatabaseInstance> DatabaseConnections { get; set; } = new List<DatabaseInstance>();
    public ICollection<StorageConfig> StorageAccessKeyReferences { get; set; } = new List<StorageConfig>();
    public ICollection<StorageConfig> StorageSecretKeyReferences { get; set; } = new List<StorageConfig>();
    public ICollection<Server> ServerSSHKeyReferences { get; set; } = new List<Server>();
    public ICollection<Server> ServerSSHPasswordReferences { get; set; } = new List<Server>();
    public ICollection<Company> CompanyCoolifyApiKeyReferences { get; set; } = new List<Company>();
    public ICollection<Backup> BackupEncryptionReferences { get; set; } = new List<Backup>();
}
