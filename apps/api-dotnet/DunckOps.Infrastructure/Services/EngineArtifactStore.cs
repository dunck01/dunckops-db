using DunckOps.Application.Interfaces;
using DunckOps.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace DunckOps.Infrastructure.Services;

// Catalog registration and lease validation belong to caller, before any stream is opened.
public sealed class EngineArtifactStore(IEngineDbContext database, IEncryptionService encryption)
    : IEngineArtifactStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string CreateEncryptedDataKey()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        try { return encryption.Encrypt(Convert.ToBase64String(key)); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    public async Task<EngineArtifactBundleReceipt> PublishAsync(EngineArtifactReplicaReference replica,
        Stream nativeArchive, CancellationToken cancellationToken)
    {
        try { return await PublishCoreAsync(replica, nativeArchive, cancellationToken); }
        catch (ObjectStoreException exception) { throw new EngineArtifactStorageException(exception.StatusCode); }
    }

    private async Task<EngineArtifactBundleReceipt> PublishCoreAsync(EngineArtifactReplicaReference replica,
        Stream nativeArchive, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromHours(12));
        var token = deadline.Token;
        using var store = await OpenAsync(replica, token);
        var objectKey = ObjectKey(replica);
        var previous = await ReadCommitAsync(store, objectKey, token);
        if (previous != null)
        {
            ValidateReceipt(previous, objectKey);
            await VerifyRemoteAsync(store, previous, token);
            await VerifyAuthenticationAsync(store, replica, previous, token);
            return previous with { ArchiveConsumed = false };
        }
        // Unknown object may be a completed upload whose response was lost. Never overwrite it.
        if (await store.ExistsAsync(objectKey, token))
            throw new InvalidOperationException("Uncommitted artifact exists; catalog reconciliation required.");

        var key = Convert.FromBase64String(encryption.Decrypt(replica.EncryptedDataKey));
        // Ciphertext-only temporary spool bounds memory and keeps plaintext off disk.
        var temporary = Path.Combine(Path.GetTempPath(), "dunckops-artifact-" + Guid.NewGuid().ToString("N"));
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite,
            Share = FileShare.None, BufferSize = 65536, Options = FileOptions.Asynchronous | FileOptions.DeleteOnClose };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        await using var spool = new FileStream(temporary, options);
        EngineArtifactCrypto.Digest digest;
        try { digest = await EngineArtifactCrypto.EncryptAsync(nativeArchive, spool, key, replica, token); }
        finally { CryptographicOperations.ZeroMemory(key); }
        spool.Position = 0;
        var version = await store.PutAsync(objectKey, spool, spool.Length, "application/octet-stream", ifNoneMatch: true, token);
        var receipt = new EngineArtifactBundleReceipt(objectKey, digest.PlainSha256, digest.CipherSha256,
            digest.PlainSizeBytes, digest.CipherSizeBytes, version);
        await VerifyRemoteAsync(store, receipt, token);
        await VerifyAuthenticationAsync(store, replica, receipt, token);
        await using (var body = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(receipt, Json)))
            await store.PutAsync(CommitKey(objectKey), body, body.Length, "application/json", ifNoneMatch: true, token);
        var committed = await ReadCommitAsync(store, objectKey, token);
        if (committed != receipt) throw new InvalidDataException("Artifact commit verification failed.");
        return receipt;
    }

    public async Task DeleteAsync(EngineArtifactReplicaReference replica, EngineArtifactBundleReceipt receipt,
        CancellationToken cancellationToken)
    {
        try { await DeleteCoreAsync(replica, receipt, cancellationToken); }
        catch (ObjectStoreException exception) { throw new EngineArtifactStorageException(exception.StatusCode); }
    }

    private async Task DeleteCoreAsync(EngineArtifactReplicaReference replica, EngineArtifactBundleReceipt receipt,
        CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromHours(1));
        var token = deadline.Token;
        ValidateReceipt(receipt, ObjectKey(replica));
        using var store = await OpenAsync(replica, token);
        var objectKey = ObjectKey(replica);
        await store.DeleteAsync(objectKey, receipt.ObjectVersionId, token);
        await store.DeleteAsync(CommitKey(objectKey), null, token);
    }

    public async Task RecoverAsync(EngineArtifactReplicaReference replica, EngineArtifactBundleReceipt receipt,
        Stream destination, CancellationToken cancellationToken)
    {
        try { await RecoverCoreAsync(replica, receipt, destination, cancellationToken); }
        catch (ObjectStoreException exception) { throw new EngineArtifactStorageException(exception.StatusCode); }
    }

    private async Task RecoverCoreAsync(EngineArtifactReplicaReference replica, EngineArtifactBundleReceipt receipt,
        Stream destination, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromHours(12));
        var token = deadline.Token;
        ValidateReceipt(receipt, ObjectKey(replica));
        var registered = await database.EngineSnapshotReplicas.AsNoTracking()
            .SingleOrDefaultAsync(r => r.Id == replica.ReplicaId && r.CompanyId == replica.CompanyId &&
                r.StorageConfigId == replica.StorageConfigId && r.State == "published" && r.Encrypted, token)
            ?? throw new UnauthorizedAccessException("Artifact replica is not published in catalog.");
        if (registered.ObjectKey != receipt.ObjectKey || registered.PlaintextSha256 != receipt.PlainSha256 ||
            registered.CiphertextSha256 != receipt.CipherSha256 || registered.PlaintextBytes != receipt.PlainSizeBytes ||
            registered.CiphertextBytes != receipt.CipherSizeBytes)
            throw new UnauthorizedAccessException("Artifact receipt does not match catalog.");
        using var store = await OpenAsync(replica, token);
        if (await ReadCommitAsync(store, receipt.ObjectKey, token) != receipt)
            throw new InvalidDataException("Artifact commit does not match registered receipt.");
        var opened = await store.OpenReadAsync(receipt.ObjectKey, receipt.ObjectVersionId, token)
            ?? throw new InvalidDataException("Artifact object is missing.");
        await using var content = opened.Content;
        if (opened.Length != receipt.CipherSizeBytes)
            throw new InvalidDataException("Artifact ciphertext length mismatch.");
        var key = Convert.FromBase64String(encryption.Decrypt(replica.EncryptedDataKey));
        EngineArtifactCrypto.Digest digest;
        try { digest = await EngineArtifactCrypto.DecryptAsync(content, destination, key, replica, token); }
        finally { CryptographicOperations.ZeroMemory(key); }
        if (digest.PlainSha256 != receipt.PlainSha256 || digest.CipherSha256 != receipt.CipherSha256 ||
            digest.PlainSizeBytes != receipt.PlainSizeBytes || digest.CipherSizeBytes != receipt.CipherSizeBytes)
            throw new InvalidDataException("Artifact bundle integrity mismatch.");
    }

    private async Task<IObjectStore> OpenAsync(EngineArtifactReplicaReference replica, CancellationToken token)
    {
        _ = ObjectKey(replica);
        var registered = await database.EngineSnapshotReplicas.AsNoTracking()
            .SingleOrDefaultAsync(r => r.Id == replica.ReplicaId && r.CompanyId == replica.CompanyId &&
                r.StorageConfigId == replica.StorageConfigId, token)
            ?? throw new UnauthorizedAccessException("Artifact replica is not registered.");
        var snapshot = await database.EngineSnapshots.AsNoTracking()
            .SingleOrDefaultAsync(s => s.Id == registered.SnapshotCatalogId && s.CompanyId == replica.CompanyId &&
                s.ProjectId == replica.ProjectId && s.SourceId == replica.SourceId && s.SnapshotId == replica.SnapshotId &&
                s.Engine == replica.Engine && s.ManifestSha256 == replica.ManifestSha256, token)
            ?? throw new UnauthorizedAccessException("Artifact snapshot is not registered.");
        if (registered.EncryptedDataKey != replica.EncryptedDataKey || string.IsNullOrWhiteSpace(registered.EncryptedDataKey) ||
            registered.ObjectKey != ObjectKey(replica) || string.IsNullOrWhiteSpace(snapshot.ManifestJson))
            throw new UnauthorizedAccessException("Artifact reference does not match immutable catalog.");
        if (!await database.EngineSources.AsNoTracking().AnyAsync(s => s.Id == replica.SourceId &&
            s.CompanyId == replica.CompanyId && s.ProjectId == replica.ProjectId && s.Engine == replica.Engine, token))
            throw new UnauthorizedAccessException("Artifact source is not authorized.");
        var storage = await database.StorageConfigs.AsNoTracking()
            .Include(s => s.AccessKeySecret).Include(s => s.SecretKeySecret)
            .SingleOrDefaultAsync(s => s.Id == replica.StorageConfigId && s.CompanyId == replica.CompanyId &&
                s.ProjectId == replica.ProjectId && s.Project.CompanyId == replica.CompanyId, token)
            ?? throw new UnauthorizedAccessException("Artifact storage is not authorized.");
        if (storage.Provider != DunckOps.Domain.Enums.StorageProvider.Local &&
            (storage.AccessKeySecret?.CompanyId != replica.CompanyId || storage.SecretKeySecret?.CompanyId != replica.CompanyId ||
            string.IsNullOrWhiteSpace(storage.Bucket))) throw new UnauthorizedAccessException("Artifact credentials are not authorized.");
        return ObjectStoreFactory.Create(storage, encryption);
    }

    private static string ObjectKey(EngineArtifactReplicaReference replica)
    {
        if (replica.CompanyId == Guid.Empty || replica.ProjectId == Guid.Empty || replica.StorageConfigId == Guid.Empty ||
            replica.SourceId == Guid.Empty || replica.SnapshotId == Guid.Empty || replica.ReplicaId == Guid.Empty ||
            replica.Engine is not ("mysql" or "mariadb" or "mongodb" or "cassandra") || !Hash(replica.ManifestSha256))
            throw new ArgumentException("Invalid artifact replica reference.");
        return $"engine-artifacts/v1/{replica.CompanyId:N}/{replica.Engine}/{replica.SourceId:N}/{replica.SnapshotId:N}/{replica.ReplicaId:N}/bundle.aesgcm";
    }

    private static bool Hash(string value) => value.Length == 64 && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static string CommitKey(string key) => key[..^"bundle.aesgcm".Length] + "commit.json";

    private static void ValidateReceipt(EngineArtifactBundleReceipt receipt, string objectKey)
    {
        if (receipt.ObjectKey != objectKey || !Hash(receipt.PlainSha256) || !Hash(receipt.CipherSha256) ||
            receipt.PlainSizeBytes < 0 || receipt.PlainSizeBytes > EngineArtifactCrypto.MaximumPlainSize ||
            receipt.CipherSizeBytes != receipt.PlainSizeBytes + 24 + 20 *
                ((receipt.PlainSizeBytes + EngineArtifactCrypto.FrameSize - 1) / EngineArtifactCrypto.FrameSize + 1))
            throw new InvalidDataException("Invalid artifact receipt.");
    }

    private static async Task<EngineArtifactBundleReceipt?> ReadCommitAsync(IObjectStore store, string key, CancellationToken token)
    {
        var bytes = await store.ReadSmallAsync(CommitKey(key), 16384, token);
        if (bytes is null) return null;
        if (bytes.Length < 1) throw new InvalidDataException("Invalid artifact commit length.");
        return JsonSerializer.Deserialize<EngineArtifactBundleReceipt>(bytes, Json)
            ?? throw new InvalidDataException("Invalid artifact commit.");
    }

    private static async Task VerifyRemoteAsync(IObjectStore store, EngineArtifactBundleReceipt receipt, CancellationToken token)
    {
        var opened = await store.OpenReadAsync(receipt.ObjectKey, receipt.ObjectVersionId, token)
            ?? throw new InvalidDataException("Artifact object is missing.");
        await using var content = opened.Content;
        if (opened.Length != receipt.CipherSizeBytes) throw new InvalidDataException("Artifact length mismatch.");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var bytes = new byte[65536];
        long length = 0;
        int count;
        while ((count = await content.ReadAsync(bytes, token)) != 0)
        {
            length += count;
            if (length > receipt.CipherSizeBytes) throw new InvalidDataException("Artifact length exceeded.");
            hash.AppendData(bytes.AsSpan(0, count));
        }
        if (length != receipt.CipherSizeBytes || Convert.ToHexStringLower(hash.GetHashAndReset()) != receipt.CipherSha256)
            throw new InvalidDataException("Artifact ciphertext checksum mismatch.");
    }

    private async Task VerifyAuthenticationAsync(IObjectStore store,
        EngineArtifactReplicaReference replica, EngineArtifactBundleReceipt receipt, CancellationToken token)
    {
        var opened = await store.OpenReadAsync(receipt.ObjectKey, receipt.ObjectVersionId, token)
            ?? throw new InvalidDataException("Artifact object is missing.");
        await using var content = opened.Content;
        if (opened.Length != receipt.CipherSizeBytes) throw new InvalidDataException("Artifact ciphertext length mismatch.");
        var key = Convert.FromBase64String(encryption.Decrypt(replica.EncryptedDataKey));
        EngineArtifactCrypto.Digest digest;
        try { digest = await EngineArtifactCrypto.DecryptAsync(content, Stream.Null, key, replica, token); }
        finally { CryptographicOperations.ZeroMemory(key); }
        if (digest.PlainSha256 != receipt.PlainSha256 || digest.CipherSha256 != receipt.CipherSha256 ||
            digest.PlainSizeBytes != receipt.PlainSizeBytes || digest.CipherSizeBytes != receipt.CipherSizeBytes)
            throw new InvalidDataException("Artifact authenticated checksum mismatch.");
    }
}

internal sealed class EngineArtifactStorageException(HttpStatusCode statusCode)
    : IOException("Artifact storage operation failed.")
{
    public HttpStatusCode StatusCode { get; } = statusCode;
}
