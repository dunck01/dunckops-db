using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text;
using System.IO;

namespace DunckOps.Application.Commands.Admin;

public record RotateMasterKeyCommand(string OldKey, string NewKey) : IRequest<bool>;

public class RotateMasterKeyCommandHandler : IRequestHandler<RotateMasterKeyCommand, bool>
{
    private readonly IApplicationDbContext _context;

    public RotateMasterKeyCommandHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    private static string Decrypt(string cipherText, string encryptionKey)
    {
        // Simple AES decryption matching the encryption pattern used in EncryptionService
        var fullCipher = Convert.FromBase64String(cipherText);
        var iv = new byte[16];
        var cipher = new byte[fullCipher.Length - 16];

        Buffer.BlockCopy(fullCipher, 0, iv, 0, iv.Length);
        Buffer.BlockCopy(fullCipher, 16, cipher, 0, cipher.Length);

        using var aes = Aes.Create();
        aes.Key = Encoding.UTF8.GetBytes(encryptionKey.PadRight(32).Substring(0, 32));
        aes.IV = iv;

        using var decryptor = aes.CreateDecryptor(aes.Key, aes.IV);
        using var ms = new MemoryStream(cipher);
        using var cs = new CryptoStream(ms, decryptor, CryptoStreamMode.Read);
        using var sr = new StreamReader(cs);

        return sr.ReadToEnd();
    }

    private static string Encrypt(string plainText, string encryptionKey)
    {
        using var aes = Aes.Create();
        aes.Key = Encoding.UTF8.GetBytes(encryptionKey.PadRight(32).Substring(0, 32));
        aes.GenerateIV();

        using var encryptor = aes.CreateEncryptor(aes.Key, aes.IV);
        using var ms = new MemoryStream();
        using (var cs = new CryptoStream(ms, encryptor, CryptoStreamMode.Write))
        using (var sw = new StreamWriter(cs))
        {
            sw.Write(plainText);
        }

        var cipher = ms.ToArray();
        var result = new byte[aes.IV.Length + cipher.Length];
        Buffer.BlockCopy(aes.IV, 0, result, 0, aes.IV.Length);
        Buffer.BlockCopy(cipher, 0, result, aes.IV.Length, cipher.Length);

        return Convert.ToBase64String(result);
    }

    public async Task<bool> Handle(RotateMasterKeyCommand request, CancellationToken cancellationToken)
    {
        var secrets = await _context.Secrets.ToListAsync(cancellationToken);
        int updated = 0;

        foreach (var secret in secrets)
        {
            try
            {
                var decrypted = Decrypt(secret.EncryptedValue, request.OldKey);
                var reEncrypted = Encrypt(decrypted, request.NewKey);
                secret.UpdateValue(reEncrypted);
                updated++;
            }
            catch
            {
                // If it fails to decrypt with OldKey, it might be corrupted or already encrypted with another key.
                // We skip it to avoid crashing the whole process.
            }
        }

        if (updated > 0)
        {
            _context.Secrets.UpdateRange(secrets);
            await _context.SaveChangesAsync(cancellationToken);
        }

        return true;
    }
}
