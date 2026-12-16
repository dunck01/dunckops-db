using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DunckOps.Application.Interfaces;

namespace DunckOps.Infrastructure.Services;

public class EncryptionService : IEncryptionService, IEncryptionKeyRotation
{
    private const string Prefix = "v1:gcm";
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private readonly byte[] _encryptionKey;
    private readonly string _legacyKey;
    private readonly Dictionary<string, byte[]> _keyRing = new(StringComparer.Ordinal);
    private readonly string _activeKeyId;
    public EncryptionKeyStatus KeyStatus => new(_activeKeyId, _keyRing.Keys.Prepend("legacy").ToArray());

    public EncryptionService()
    {
        var key = Environment.GetEnvironmentVariable("Encryption__MasterKey") 
               ?? Environment.GetEnvironmentVariable("Encryption:MasterKey");

        if (string.IsNullOrEmpty(key))
        {
            throw new InvalidOperationException("Encryption__MasterKey environment variable is not configured. The application cannot start without a master encryption key.");
        }
        
        _legacyKey = key;
        _encryptionKey = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        _activeKeyId = Environment.GetEnvironmentVariable("Encryption__ActiveKeyId") ?? "legacy";
        var ring = Environment.GetEnvironmentVariable("Encryption__KeyRing");
        if (!string.IsNullOrEmpty(ring))
        {
            using var document = JsonDocument.Parse(ring, new JsonDocumentOptions { MaxDepth = 2 });
            if (document.RootElement.ValueKind != JsonValueKind.Object || document.RootElement.EnumerateObject().Count() > 16)
                throw new InvalidOperationException("Invalid encryption key ring configuration.");
            foreach (var item in document.RootElement.EnumerateObject())
            {
                if (!Regex.IsMatch(item.Name, @"\A[a-zA-Z0-9_-]{1,32}\z") || item.Name == "legacy" || _keyRing.ContainsKey(item.Name) || item.Value.ValueKind != JsonValueKind.String)
                    throw new InvalidOperationException("Invalid encryption key ring configuration.");
                byte[] bytes;
                try { bytes = Convert.FromBase64String(item.Value.GetString()!); }
                catch { throw new InvalidOperationException("Invalid encryption key ring material."); }
                if (bytes.Length != 32) throw new InvalidOperationException("Encryption ring keys must contain 32 random bytes.");
                _keyRing.Add(item.Name, bytes);
            }
        }
        if (_activeKeyId != "legacy" && !_keyRing.ContainsKey(_activeKeyId))
            throw new InvalidOperationException("Active encryption key is absent from the key ring.");
    }

    public string Encrypt(string plainText)
    {
        if (string.IsNullOrEmpty(plainText)) return string.Empty;

        if (plainText.StartsWith(Prefix + ":", StringComparison.Ordinal) || plainText.StartsWith("v2:gcm:", StringComparison.Ordinal))
        {
            return plainText;
        }

        return EncryptPlaintext(plainText);
    }

    private string EncryptPlaintext(string plainText)
    {

        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var plainBytes = Encoding.UTF8.GetBytes(plainText);
        var cipherBytes = new byte[plainBytes.Length];
        var tag = new byte[TagSize];

        try
        {
            using var aes = new AesGcm(_activeKeyId == "legacy" ? _encryptionKey : _keyRing[_activeKeyId], TagSize);
            var aad = _activeKeyId == "legacy" ? null : Encoding.ASCII.GetBytes("dunckops:v2:" + _activeKeyId);
            aes.Encrypt(nonce, plainBytes, cipherBytes, tag, aad);
            var prefix = _activeKeyId == "legacy" ? Prefix : "v2:gcm:" + _activeKeyId;
            return string.Join(':', prefix, Convert.ToBase64String(nonce), Convert.ToBase64String(tag), Convert.ToBase64String(cipherBytes));
        }
        finally { CryptographicOperations.ZeroMemory(plainBytes); }
    }

    public string Decrypt(string cipherText)
    {
        if (string.IsNullOrEmpty(cipherText)) return string.Empty;
        if (cipherText.StartsWith("v2:gcm:", StringComparison.Ordinal))
        {
            var v2 = cipherText.Split(':');
            if (v2.Length != 6 || !_keyRing.TryGetValue(v2[2], out var key)) throw new CryptographicException("Encryption key version is unavailable.");
            var clear = new byte[Convert.FromBase64String(v2[5]).Length];
            try
            {
                using var gcm = new AesGcm(key, TagSize);
                gcm.Decrypt(Convert.FromBase64String(v2[3]), Convert.FromBase64String(v2[5]), Convert.FromBase64String(v2[4]), clear,
                    Encoding.ASCII.GetBytes("dunckops:v2:" + v2[2]));
                return Encoding.UTF8.GetString(clear);
            }
            finally { CryptographicOperations.ZeroMemory(clear); }
        }

        var parts = cipherText.Split(':', 5);
        if (parts.Length != 5 || parts[0] != "v1" || parts[1] != "gcm")
        {
            return DecryptLegacyAes(cipherText);
        }

        var nonce = Convert.FromBase64String(parts[2]);
        var tag = Convert.FromBase64String(parts[3]);
        var cipher = Convert.FromBase64String(parts[4]);
        var plainBytes = new byte[cipher.Length];

        try
        {
            using var aes = new AesGcm(_encryptionKey, TagSize);
            aes.Decrypt(nonce, cipher, tag, plainBytes);
            return Encoding.UTF8.GetString(plainBytes);
        }
        finally { CryptographicOperations.ZeroMemory(plainBytes); }
    }

    public string GetKeyId(string ciphertext) => ciphertext.StartsWith("v2:gcm:", StringComparison.Ordinal) ? ciphertext.Split(':')[2] : "legacy";
    public string Reencrypt(string ciphertext) => string.IsNullOrEmpty(ciphertext) || GetKeyId(ciphertext) == _activeKeyId
        ? ciphertext : EncryptPlaintext(Decrypt(ciphertext));

    private string DecryptLegacyAes(string cipherText)
    {
        try
        {
            var fullCipher = Convert.FromBase64String(cipherText);
            if (fullCipher.Length <= 16)
            {
                throw new CryptographicException("Encrypted value format is invalid.");
            }

            var iv = new byte[16];
            var cipher = new byte[fullCipher.Length - iv.Length];

            Buffer.BlockCopy(fullCipher, 0, iv, 0, iv.Length);
            Buffer.BlockCopy(fullCipher, iv.Length, cipher, 0, cipher.Length);

            var key = _legacyKey;

            using var aes = Aes.Create();
            aes.Key = Encoding.UTF8.GetBytes(key.PadRight(32).Substring(0, 32));
            aes.IV = iv;

            using var decryptor = aes.CreateDecryptor(aes.Key, aes.IV);
            using var ms = new MemoryStream(cipher);
            using var cs = new CryptoStream(ms, decryptor, CryptoStreamMode.Read);
            using var sr = new StreamReader(cs);

            return sr.ReadToEnd();
        }
        catch (FormatException ex)
        {
            throw new CryptographicException("Invalid legacy encrypted value format.", ex);
        }
    }
}
