namespace DunckOps.Domain.Entities;

// Dedicated encrypted credential record; never use the ciphertext as an audit or log value.
public sealed class ServerAgentCredential : Entity
{
    public Guid CompanyId { get; private set; }
    public string EncryptedValue { get; private set; } = string.Empty;

    private ServerAgentCredential() { }

    public void RotateEncryptedValue(string encryptedValue)
    {
        if (string.IsNullOrWhiteSpace(encryptedValue)) throw new ArgumentException("Invalid encrypted credential.");
        EncryptedValue = encryptedValue; MarkAsUpdated();
    }

    public static ServerAgentCredential CreateEncrypted(Guid companyId, string encryptedValue)
    {
        if (companyId == Guid.Empty || string.IsNullOrWhiteSpace(encryptedValue))
            throw new ArgumentException("Invalid encrypted agent credential.");
        return new ServerAgentCredential { CompanyId = companyId, EncryptedValue = encryptedValue };
    }
}
