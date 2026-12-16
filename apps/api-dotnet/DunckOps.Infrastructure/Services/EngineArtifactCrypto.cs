using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using DunckOps.Application.Interfaces;

namespace DunckOps.Infrastructure.Services;

/// <summary>Versioned, bounded AES-256-GCM frames. Terminal frame authenticates total length.</summary>
public static class EngineArtifactCrypto
{
    public const int FrameSize = 1024 * 1024;
    public const long MaximumPlainSize = 1L << 40;
    private static readonly byte[] Magic = "DKEA0001"u8.ToArray();

    public sealed record Digest(string PlainSha256, string CipherSha256, long PlainSizeBytes, long CipherSizeBytes);

    public static Task<Digest> EncryptAsync(Stream source, Stream destination, byte[] key,
        EngineArtifactReplicaReference replica, CancellationToken token) =>
        TransferAsync(source, destination, key, replica, true, token);

    public static Task<Digest> DecryptAsync(Stream source, Stream destination, byte[] key,
        EngineArtifactReplicaReference replica, CancellationToken token) =>
        TransferAsync(source, destination, key, replica, false, token);

    // Shared cryptographic framing only. PostgreSQL keeps a separate catalog, identity and AAD namespace.
    public static Task<Digest> TransferPostgresAsync(Stream source, Stream destination, byte[] key,
        Guid companyId, Guid provisionId, Guid protectionId, Guid archiveId, string bindingSha256, bool encrypt, CancellationToken token)
    {
        if (companyId == Guid.Empty || provisionId == Guid.Empty || protectionId == Guid.Empty || archiveId == Guid.Empty ||
            bindingSha256.Length != 64 || bindingSha256.Any(c => !char.IsAsciiHexDigit(c))) throw new ArgumentException("Invalid PostgreSQL archive identity.");
        return TransferCoreAsync(source, destination, key,
            $"remote-postgres/v1/{companyId:N}/{provisionId:N}/{protectionId:N}/{archiveId:N}/{bindingSha256}", encrypt, token);
    }

    // Logical dumps of external databases: same framing, separate identity namespace.
    public static Task<Digest> TransferLogicalAsync(Stream source, Stream destination, byte[] key,
        Guid companyId, Guid databaseId, Guid backupId, string engine, bool encrypt, CancellationToken token)
    {
        if (companyId == Guid.Empty || databaseId == Guid.Empty || backupId == Guid.Empty || engine is not ("postgresql" or "mysql" or "mariadb" or "mongodb"))
            throw new ArgumentException("Invalid logical backup identity.");
        return TransferCoreAsync(source, destination, key, $"logical-backups/v1/{companyId:N}/{engine}/{databaseId:N}/{backupId:N}", encrypt, token);
    }

    private static Task<Digest> TransferAsync(Stream source, Stream destination, byte[] key,
        EngineArtifactReplicaReference replica, bool encrypt, CancellationToken token)
    {
        if (key.Length != 32) throw new CryptographicException("Invalid artifact data key.");
        if (replica.CompanyId == Guid.Empty || replica.SourceId == Guid.Empty ||
            replica.SnapshotId == Guid.Empty || replica.ReplicaId == Guid.Empty ||
            replica.Engine is not ("mysql" or "mariadb" or "mongodb" or "cassandra"))
             throw new ArgumentException("Invalid artifact identity.");
        return TransferCoreAsync(source, destination, key,
            $"engine-artifacts/v1/{replica.CompanyId:N}/{replica.Engine}/{replica.SourceId:N}/{replica.SnapshotId:N}/{replica.ReplicaId:N}/{replica.ManifestSha256}", encrypt, token);
    }

    private static async Task<Digest> TransferCoreAsync(Stream source, Stream destination, byte[] key,
        string identity, bool encrypt, CancellationToken token)
    {
        if (key.Length != 32) throw new CryptographicException("Invalid artifact data key.");
        using var plainHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var cipherHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var plain = new byte[FrameSize];
        var cipher = new byte[FrameSize];
        var header = new byte[24];
        Magic.CopyTo(header, 0);
        // 128 random bits select a per-publication subkey; retry never reuses frame key/nonce.
        if (encrypt) RandomNumberGenerator.Fill(header.AsSpan(8));
        else
        {
            await source.ReadExactlyAsync(header, token);
            if (!header.AsSpan(0, 8).SequenceEqual(Magic)) throw new InvalidDataException("Invalid artifact header.");
        }
        var frameKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, key, 32, header[8..], Magic);
        using var frames = new AesGcm(frameKey, 16);
        CryptographicOperations.ZeroMemory(frameKey);
        var binding = Encoding.UTF8.GetBytes(identity);
        var aad = new byte[binding.Length + header.Length + 16];
        binding.CopyTo(aad, 0);
        header.CopyTo(aad, binding.Length);
        var lengthBytes = new byte[4];
        var tag = new byte[16];
        var nonce = new byte[12];
        long plainSize = 0, cipherSize = header.Length;
        ulong counter = 0;
        cipherHash.AppendData(header);
        if (encrypt) await destination.WriteAsync(header, token);
        try
        {
            while (true)
            {
                int length;
                if (encrypt)
                {
                    length = 0;
                    while (length < FrameSize)
                    {
                        var count = await source.ReadAsync(plain.AsMemory(length, FrameSize - length), token);
                        if (count == 0) break;
                        length += count;
                    }
                    BinaryPrimitives.WriteInt32BigEndian(lengthBytes, length);
                }
                else
                {
                    await source.ReadExactlyAsync(lengthBytes, token);
                    length = BinaryPrimitives.ReadInt32BigEndian(lengthBytes);
                    if (length < 0 || length > FrameSize) throw new InvalidDataException("Invalid artifact frame length.");
                }
                if (plainSize + length > MaximumPlainSize) throw new InvalidDataException("Artifact size limit exceeded.");
                BinaryPrimitives.WriteUInt64BigEndian(nonce.AsSpan(4), counter);
                BinaryPrimitives.WriteUInt64BigEndian(aad.AsSpan(binding.Length + header.Length), counter);
                BinaryPrimitives.WriteInt64BigEndian(aad.AsSpan(binding.Length + header.Length + 8), plainSize);
                if (encrypt)
                {
                    frames.Encrypt(nonce, plain.AsSpan(0, length), cipher.AsSpan(0, length), tag, aad);
                    await destination.WriteAsync(lengthBytes, token);
                    await destination.WriteAsync(cipher.AsMemory(0, length), token);
                    await destination.WriteAsync(tag, token);
                }
                else
                {
                    await source.ReadExactlyAsync(cipher.AsMemory(0, length), token);
                    await source.ReadExactlyAsync(tag, token);
                    frames.Decrypt(nonce, cipher.AsSpan(0, length), tag, plain.AsSpan(0, length), aad);
                }
                cipherHash.AppendData(lengthBytes);
                cipherHash.AppendData(cipher.AsSpan(0, length));
                cipherHash.AppendData(tag);
                cipherSize += length + 20;
                if (length == 0)
                {
                    if (!encrypt && await source.ReadAsync(lengthBytes.AsMemory(0, 1), token) != 0)
                        throw new InvalidDataException("Trailing artifact data.");
                    break;
                }
                plainHash.AppendData(plain.AsSpan(0, length));
                if (!encrypt) await destination.WriteAsync(plain.AsMemory(0, length), token);
                plainSize += length;
                counter = checked(counter + 1);
            }
            return new(Convert.ToHexStringLower(plainHash.GetHashAndReset()),
                Convert.ToHexStringLower(cipherHash.GetHashAndReset()), plainSize, cipherSize);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
            CryptographicOperations.ZeroMemory(cipher);
        }
    }
}
