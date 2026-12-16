namespace DunckOps.Domain.Enums;

public enum StorageProvider
{
    R2,
    S3,
    Minio,
    CustomS3,
    // Local disk or a NAS mounted under the backups volume (/backups).
    Local,
    // Azure Blob Storage: Bucket = container, access key = account name, secret key = account key.
    Azure,
    // SFTP: Endpoint = host:port, Bucket = base directory, access key = user, secret key = password or private key.
    Sftp,
}
