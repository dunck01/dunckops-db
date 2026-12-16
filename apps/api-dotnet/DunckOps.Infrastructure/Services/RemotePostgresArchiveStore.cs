using Amazon.Runtime;
using Amazon.S3;
using DunckOps.Application.Commands.ControlPlane;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Infrastructure.Storage;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace DunckOps.Infrastructure.Services;

// Dedicated store: never consult EngineSources, legacy manifests, global agent or provider-specific prefixes.
public sealed class RemotePostgresArchiveStore(IEncryptionService encryption)
{
    public const long MaximumArchiveBytes = 512L * 1024 * 1024;

    private IObjectStore Open(RemotePostgresProtection row)
    {
        var snapshot = JsonSerializer.Deserialize<RemotePostgresStorageSnapshot>(row.StorageSnapshotJson) ?? throw new InvalidOperationException();
        if (snapshot.StorageId != row.StorageConfigId || string.IsNullOrWhiteSpace(snapshot.Bucket)) throw new InvalidOperationException();
        if (snapshot.Provider is StorageProvider.Azure or StorageProvider.Sftp)
        {
            // Rebuild the destination exactly as snapshotted; the live storage row is never consulted.
            var storage = new StorageConfig
            {
                Id = snapshot.StorageId, Provider = snapshot.Provider.Value, Bucket = snapshot.Bucket, Region = snapshot.Region,
                Endpoint = snapshot.Provider == StorageProvider.Azure ? (snapshot.Endpoint == "azure-public" ? "" : snapshot.Endpoint) : snapshot.Endpoint,
                HostKeyFingerprint = snapshot.HostKeyFingerprint,
                AccessKeySecret = new Secret { EncryptedValue = snapshot.AccessKeyCiphertext },
                SecretKeySecret = new Secret { EncryptedValue = snapshot.SecretKeyCiphertext }
            };
            return ObjectStoreFactory.Create(storage, encryption);
        }
        if (!Uri.TryCreate(snapshot.Endpoint, UriKind.Absolute, out var uri) ||
            uri.Scheme != "https" || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0) throw new InvalidOperationException();
        return new S3ObjectStore(new AmazonS3Client(new BasicAWSCredentials(encryption.Decrypt(snapshot.AccessKeyCiphertext), encryption.Decrypt(snapshot.SecretKeyCiphertext)),
            new AmazonS3Config { ServiceURL = snapshot.Endpoint, ForcePathStyle = true, AuthenticationRegion = snapshot.Region,
                MaxErrorRetry = 0, Timeout = TimeSpan.FromMinutes(5), HttpClientFactory = new NoRedirectFactory() }), snapshot.Bucket);
    }

    public async Task ProbeAsync(RemotePostgresProtection row, CancellationToken ct)
    {
        using var store = Open(row);
        await foreach (var _ in store.ListAsync($"remote-postgres/v1/{row.CompanyId:N}/{row.ProvisionId:N}/{row.Id:N}/", ct)) break;
    }

    public async Task PublishOnceAsync(RemotePostgresProtection row, RemotePostgresArchive artifact,
        Func<Func<Stream, CancellationToken, Task>, CancellationToken, Task> read,
        Func<EngineArtifactCrypto.Digest, CancellationToken, Task> persistDigest, CancellationToken ct)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(Path.GetTempPath()))!;
        if (new DriveInfo(root).AvailableFreeSpace < MaximumArchiveBytes + 1024L * 1024 * 1024) throw new IOException("Archive spool capacity unavailable.");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None,
            BufferSize = 65536, Options = FileOptions.Asynchronous | FileOptions.DeleteOnClose };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        await using var spool = new FileStream(Path.Combine(Path.GetTempPath(), "dunckops-pg-cipher-" + Guid.NewGuid().ToString("N")), options);
        EngineArtifactCrypto.Digest? digest = null;
        await read(async (source, token) =>
        {
            using var bounded = new BoundedReadStream(source, MaximumArchiveBytes);
            var key = Convert.FromBase64String(encryption.Decrypt(row.EncryptedDataKey));
            try { digest = await EngineArtifactCrypto.TransferPostgresAsync(bounded, spool, key, row.CompanyId, row.ProvisionId, row.Id, artifact.Id, artifact.BindingSha256, true, token); }
            finally { CryptographicOperations.ZeroMemory(key); }
        }, ct);
        if (digest is null || digest.PlainSizeBytes <= 0) throw new InvalidDataException();
        // Persist the ciphertext receipt BEFORE the first remote PUT. Unknown results can only be inspected.
        await persistDigest(digest, ct);
        spool.Position = 0;
        using var store = Open(row);
        // Defense in depth for restored control databases or a pre-existing key. The conditional PUT
        // remains mandatory; a read-before-write check alone cannot fence concurrent writers.
        if (await store.ExistsAsync(artifact.ObjectKey, ct))
            throw new InvalidOperationException("External object already exists; inspect without overwriting.");
        ct.ThrowIfCancellationRequested();
        await store.PutAsync(artifact.ObjectKey, spool, spool.Length, "application/octet-stream", ifNoneMatch: true, ct);
    }

    public async Task<bool> VerifyAsync(RemotePostgresProtection row, RemotePostgresArchive artifact, CancellationToken ct)
    {
        if (artifact.PlainSha256 is null || artifact.CipherSha256 is null || artifact.PlainBytes is null or <= 0 || artifact.PlainBytes > MaximumArchiveBytes ||
            artifact.CipherBytes is null or <= 0 || artifact.CipherBytes > MaximumArchiveBytes + 1024 * 1024) return false;
        using var store = Open(row);
        if (await store.OpenReadAsync(artifact.ObjectKey, null, ct) is not { } response) return false;
        await using (response.Content)
        {
            if (response.Length != artifact.CipherBytes) return false;
            using var bounded = new BoundedReadStream(response.Content, artifact.CipherBytes.Value);
            var key = Convert.FromBase64String(encryption.Decrypt(row.EncryptedDataKey));
            EngineArtifactCrypto.Digest digest;
            try { digest = await EngineArtifactCrypto.TransferPostgresAsync(bounded, Stream.Null, key, row.CompanyId, row.ProvisionId, row.Id, artifact.Id, artifact.BindingSha256, false, ct); }
            finally { CryptographicOperations.ZeroMemory(key); }
            return digest.PlainSha256 == artifact.PlainSha256 && digest.CipherSha256 == artifact.CipherSha256 &&
                digest.PlainSizeBytes == artifact.PlainBytes && digest.CipherSizeBytes == artifact.CipherBytes;
        }
    }

    public async Task MaterializeVerifiedAsync(RemotePostgresProtection row, RemotePostgresArchive artifact, string path, CancellationToken ct)
    {
        if (artifact.State != "verified" || artifact.PlainSha256 is null || artifact.CipherSha256 is null || artifact.PlainBytes is null or <= 0 ||
            artifact.PlainBytes > MaximumArchiveBytes || artifact.CipherBytes is null or <= 0) throw new InvalidDataException();
        using var store = Open(row);
        var response = await store.OpenReadAsync(artifact.ObjectKey, null, ct) ?? throw new InvalidDataException();
        await using var content = response.Content;
        if (response.Length != artifact.CipherBytes) throw new InvalidDataException();
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None,
            Options = FileOptions.Asynchronous };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        await using var spool = new FileStream(path, options);
        var key = Convert.FromBase64String(encryption.Decrypt(row.EncryptedDataKey));
        EngineArtifactCrypto.Digest digest;
        try { digest = await EngineArtifactCrypto.TransferPostgresAsync(new BoundedReadStream(content, artifact.CipherBytes.Value), spool, key,
            row.CompanyId, row.ProvisionId, row.Id, artifact.Id, artifact.BindingSha256, false, ct); }
        finally { CryptographicOperations.ZeroMemory(key); }
        if (digest.PlainSha256 != artifact.PlainSha256 || digest.CipherSha256 != artifact.CipherSha256 || digest.PlainSizeBytes != artifact.PlainBytes)
            throw new InvalidDataException();
        spool.Position = 0;
    }

    public async Task<string> DeleteOnceAsync(RemotePostgresProtection row, RemotePostgresArchive artifact, CancellationToken ct)
    {
        try
        {
            using var store = Open(row);
            await store.DeleteAsync(artifact.ObjectKey, null, ct);
            return "deleted";
        }
        catch (ObjectStoreException ex) when (ex.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized) { return "deletion_blocked"; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return "reconciliation_required"; }
    }

    private sealed class NoRedirectFactory : Amazon.Runtime.HttpClientFactory
    {
        public override HttpClient CreateHttpClient(IClientConfig clientConfig) => new(new HttpClientHandler { AllowAutoRedirect = false })
            { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
    }
    private sealed class BoundedReadStream(Stream source, long maximum) : Stream
    {
        private long count;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => count; set => throw new NotSupportedException(); }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var n = await source.ReadAsync(buffer[..(int)Math.Min(buffer.Length, maximum - count + 1)], cancellationToken);
            count += n;
            if (count > maximum) throw new InvalidDataException("Archive size limit exceeded.");
            return n;
        }
        public override int Read(byte[] buffer, int offset, int length) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int length) => throw new NotSupportedException();
    }
}
