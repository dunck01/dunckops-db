using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Azure.Storage;
using Azure.Storage.Blobs;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;

namespace DunckOps.Infrastructure.Storage;

public static class ObjectStoreFactory
{
    // Callers load AccessKeySecret/SecretKeySecret for every provider except Local.
    public static IObjectStore Create(StorageConfig storage, IEncryptionService encryption, string? endpointOverride = null)
    {
        if (storage.Provider == StorageProvider.Local) return new LocalObjectStore(WalGStoragePaths.LocalRoot);
        if (storage.AccessKeySecret is null || storage.SecretKeySecret is null)
            throw new ObjectStoreException(HttpStatusCode.BadRequest, "Storage credentials are not configured.");
        var access = encryption.Decrypt(storage.AccessKeySecret.EncryptedValue);
        var secret = encryption.Decrypt(storage.SecretKeySecret.EncryptedValue);
        switch (storage.Provider)
        {
            case StorageProvider.Azure:
            {
                if (string.IsNullOrWhiteSpace(storage.Bucket)) throw new ObjectStoreException(HttpStatusCode.BadRequest, "Azure container is required.");
                var service = new BlobServiceClient(AzureServiceUri(storage.Endpoint, access), new StorageSharedKeyCredential(access, secret));
                return new AzureBlobObjectStore(service.GetBlobContainerClient(storage.Bucket));
            }
            case StorageProvider.Sftp:
            {
                var (host, port) = SftpEndpoint(storage.Endpoint);
                return new SftpObjectStore(host, port, access, secret, storage.HostKeyFingerprint ?? "", storage.Bucket ?? "");
            }
            default:
            {
                if (string.IsNullOrWhiteSpace(storage.Bucket)) throw new ObjectStoreException(HttpStatusCode.BadRequest, "Bucket is required.");
                return new S3ObjectStore(CreateS3Client(storage.Region, endpointOverride ?? storage.Endpoint, access, secret), storage.Bucket);
            }
        }
    }

    public static AmazonS3Client CreateS3Client(string? region, string? endpoint, string accessKey, string secretKey)
    {
        var config = new AmazonS3Config
        {
            ForcePathStyle = true,
            AuthenticationRegion = string.IsNullOrWhiteSpace(region) ? "us-east-1" : region,
            // S3-compatible stores (Cloudflare R2, MinIO, others) reject the SDK's default streaming checksum trailer
            // ("STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER not implemented"); send checksums only when an operation requires them.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
        };
        if (!string.IsNullOrWhiteSpace(endpoint))
        {
            if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
                uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
                throw new ObjectStoreException(HttpStatusCode.BadRequest, "Invalid storage endpoint.");
            config.ServiceURL = uri.AbsoluteUri.TrimEnd('/');
        }
        return new AmazonS3Client(new BasicAWSCredentials(accessKey, secretKey), config);
    }

    public static Uri AzureServiceUri(string? endpoint, string account)
    {
        try { return StorageEndpoints.AzureServiceUri(endpoint, account); }
        catch (ArgumentException ex) { throw new ObjectStoreException(HttpStatusCode.BadRequest, ex.Message, ex); }
    }

    public static (string Host, int Port) SftpEndpoint(string? endpoint)
    {
        try { return StorageEndpoints.SftpEndpoint(endpoint); }
        catch (ArgumentException ex) { throw new ObjectStoreException(HttpStatusCode.BadRequest, ex.Message, ex); }
    }
}
