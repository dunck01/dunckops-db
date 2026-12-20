using System.Net;
using System.Runtime.CompilerServices;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;

namespace DunckOps.Infrastructure.Storage;

public sealed class S3ObjectStore(IAmazonS3 client, string bucket) : IObjectStore
{
    private const long SinglePutLimit = 512L * 1024 * 1024;
    private const int PartSize = 128 * 1024 * 1024;

    public IAmazonS3 Client => client;
    public string Bucket => bucket;

    // Cloudflare R2 rejects aws-chunked uploads ("STREAMING-AWS4-HMAC-SHA256-PAYLOAD not implemented"). Over HTTPS (R2,
    // AWS) send plain unsigned bodies, protected by TLS, as ReplicationService does. Plain-HTTP endpoints (a local MinIO)
    // keep signed chunked uploads: an unchunked signed body would need a second pass over streams that cannot rewind.
    private bool UnsignedPayload => client.Config.ServiceURL is not { Length: > 0 } url || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    public async Task<string?> PutAsync(string key, Stream content, long length, string contentType, bool ifNoneMatch, CancellationToken ct)
    {
        try
        {
            if (length <= SinglePutLimit || !content.CanSeek)
            {
                var put = new PutObjectRequest
                {
                    BucketName = bucket, Key = key, InputStream = content, AutoCloseStream = false, ContentType = contentType,
                    UseChunkEncoding = !UnsignedPayload, DisablePayloadSigning = UnsignedPayload
                };
                if (ifNoneMatch) put.IfNoneMatch = "*";
                return (await client.PutObjectAsync(put, ct)).VersionId;
            }
            var upload = await client.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = key, ContentType = contentType }, ct);
            try
            {
                var parts = new List<PartETag>();
                var start = content.Position;
                while (content.Position - start < length)
                {
                    var position = content.Position;
                    var count = Math.Min(PartSize, length - (position - start));
                    using var body = new BoundedStream(content, position, count);
                    var part = await client.UploadPartAsync(new UploadPartRequest
                    {
                        BucketName = bucket, Key = key, UploadId = upload.UploadId, PartNumber = parts.Count + 1, PartSize = count, InputStream = body,
                        UseChunkEncoding = !UnsignedPayload, DisablePayloadSigning = UnsignedPayload
                    }, ct);
                    content.Position = position + count;
                    parts.Add(new PartETag(parts.Count + 1, part.ETag));
                }
                var complete = new CompleteMultipartUploadRequest { BucketName = bucket, Key = key, UploadId = upload.UploadId, PartETags = parts };
                if (ifNoneMatch) complete.IfNoneMatch = "*";
                return (await client.CompleteMultipartUploadAsync(complete, ct)).VersionId;
            }
            catch
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                try { await client.AbortMultipartUploadAsync(new AbortMultipartUploadRequest { BucketName = bucket, Key = key, UploadId = upload.UploadId }, cleanup.Token); }
                catch { /* Keep the original failure; an unknown completed object requires reconciliation. */ }
                throw;
            }
        }
        catch (AmazonServiceException ex) { throw Wrap(ex); }
    }

    public async Task<ObjectContent?> OpenReadAsync(string key, string? versionId, CancellationToken ct)
    {
        try
        {
            var response = await client.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = key, VersionId = versionId }, ct);
            return new ObjectContent(new OwnedStream(response.ResponseStream, response), response.ContentLength, response.VersionId);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound) { return null; }
        catch (AmazonServiceException ex) { throw Wrap(ex); }
    }

    public async Task<StoredObject?> HeadAsync(string key, CancellationToken ct)
    {
        try
        {
            var meta = await client.GetObjectMetadataAsync(bucket, key, ct);
            return new StoredObject(key, meta.ContentLength, meta.LastModified?.ToUniversalTime());
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound) { return null; }
        catch (AmazonServiceException ex) { throw Wrap(ex); }
    }

    public async IAsyncEnumerable<StoredObject> ListAsync(string prefix, [EnumeratorCancellation] CancellationToken ct)
    {
        var request = new ListObjectsV2Request { BucketName = bucket, Prefix = prefix };
        ListObjectsV2Response response;
        do
        {
            try { response = await client.ListObjectsV2Async(request, ct); }
            catch (AmazonServiceException ex) { throw Wrap(ex); }
            foreach (var item in response.S3Objects ?? [])
                if (item.Key.StartsWith(prefix, StringComparison.Ordinal))
                    yield return new StoredObject(item.Key, item.Size ?? 0, item.LastModified?.ToUniversalTime(), item.ETag);
            request.ContinuationToken = response.NextContinuationToken;
        } while (response.IsTruncated == true);
    }

    public async Task DeleteAsync(string key, string? versionId, CancellationToken ct)
    {
        try { await client.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = key, VersionId = versionId }, ct); }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound) { }
        catch (AmazonServiceException ex) { throw Wrap(ex); }
    }

    public void Dispose() => client.Dispose();

    private static ObjectStoreException Wrap(AmazonServiceException ex) => new(ex.StatusCode, "S3 storage operation failed.", ex);

    // Keeps the S3 response alive while the caller reads its stream.
    private sealed class OwnedStream(Stream inner, IDisposable owner) : Stream
    {
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => inner.Length; public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) { inner.Dispose(); owner.Dispose(); } base.Dispose(disposing); }
    }
}

internal sealed class BoundedStream(Stream source, long start, long length) : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => length;
    public override long Position
    {
        get => source.Position - start;
        set
        {
            if (value < 0 || value > length) throw new ArgumentOutOfRangeException(nameof(value));
            source.Position = start + value;
        }
    }
    public override int Read(byte[] buffer, int offset, int count) => source.Read(buffer, offset, (int)Math.Min(count, length - Position));
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        await source.ReadAsync(buffer[..(int)Math.Min(buffer.Length, length - Position)], cancellationToken);
    public override long Seek(long offset, SeekOrigin origin)
    {
        Position = origin switch
        {
            SeekOrigin.Begin => offset, SeekOrigin.Current => Position + offset,
            SeekOrigin.End => length + offset, _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };
        return Position;
    }
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
