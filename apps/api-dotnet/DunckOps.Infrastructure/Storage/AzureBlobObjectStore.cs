using System.Net;
using System.Runtime.CompilerServices;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;

namespace DunckOps.Infrastructure.Storage;

public sealed class AzureBlobObjectStore(BlobContainerClient container) : IObjectStore
{
    public async Task<string?> PutAsync(string key, Stream content, long length, string contentType, bool ifNoneMatch, CancellationToken ct)
    {
        try
        {
            var options = new BlobUploadOptions { HttpHeaders = new BlobHttpHeaders { ContentType = contentType } };
            if (ifNoneMatch) options.Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All };
            var response = await container.GetBlobClient(key).UploadAsync(content, options, ct);
            return response.Value.VersionId;
        }
        catch (RequestFailedException ex) { throw Wrap(ex); }
    }

    public async Task<ObjectContent?> OpenReadAsync(string key, string? versionId, CancellationToken ct)
    {
        try
        {
            var blob = container.GetBlobClient(key);
            if (!string.IsNullOrEmpty(versionId)) blob = blob.WithVersion(versionId);
            var response = await blob.DownloadStreamingAsync(cancellationToken: ct);
            return new ObjectContent(response.Value.Content, response.Value.Details.ContentLength, response.Value.Details.VersionId);
        }
        catch (RequestFailedException ex) when (ex.Status == 404) { return null; }
        catch (RequestFailedException ex) { throw Wrap(ex); }
    }

    public async Task<StoredObject?> HeadAsync(string key, CancellationToken ct)
    {
        try
        {
            var properties = await container.GetBlobClient(key).GetPropertiesAsync(cancellationToken: ct);
            return new StoredObject(key, properties.Value.ContentLength, properties.Value.LastModified.UtcDateTime);
        }
        catch (RequestFailedException ex) when (ex.Status == 404) { return null; }
        catch (RequestFailedException ex) { throw Wrap(ex); }
    }

    public async IAsyncEnumerable<StoredObject> ListAsync(string prefix, [EnumeratorCancellation] CancellationToken ct)
    {
        var pages = container.GetBlobsAsync(new GetBlobsOptions { Prefix = prefix }, ct).AsPages();
        await using var pager = pages.GetAsyncEnumerator(ct);
        while (true)
        {
            try { if (!await pager.MoveNextAsync()) yield break; }
            catch (RequestFailedException ex) { throw Wrap(ex); }
            foreach (var item in pager.Current.Values)
                yield return new StoredObject(item.Name, item.Properties.ContentLength ?? 0, item.Properties.LastModified?.UtcDateTime, item.Properties.ETag?.ToString());
        }
    }

    public async Task DeleteAsync(string key, string? versionId, CancellationToken ct)
    {
        try
        {
            var blob = container.GetBlobClient(key);
            if (!string.IsNullOrEmpty(versionId)) blob = blob.WithVersion(versionId);
            await blob.DeleteIfExistsAsync(cancellationToken: ct);
        }
        catch (RequestFailedException ex) { throw Wrap(ex); }
    }

    public void Dispose() { }

    private static ObjectStoreException Wrap(RequestFailedException ex) =>
        new(ex.Status == 409 ? HttpStatusCode.PreconditionFailed : (HttpStatusCode)ex.Status, "Azure Blob storage operation failed.", ex);
}
