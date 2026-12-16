namespace DunckOps.Application.Interfaces;

public sealed record EncryptionKeyStatus(string ActiveKeyId, string[] AvailableKeyIds);
public interface IEncryptionKeyRotation
{
    EncryptionKeyStatus KeyStatus { get; }
    string Reencrypt(string ciphertext);
    string GetKeyId(string ciphertext);
}
