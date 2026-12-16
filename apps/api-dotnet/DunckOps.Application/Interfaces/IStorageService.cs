using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Domain.Entities;

namespace DunckOps.Application.Interfaces;

public interface IStorageService
{
    Task<List<string>> ListBucketsAsync(StorageConfig storageConfig, CancellationToken cancellationToken);
    Task<List<string>> ListBucketFoldersAsync(StorageConfig storageConfig, string bucketName, CancellationToken cancellationToken);
    Task<int> DeleteDatabaseContentAsync(StorageConfig storageConfig, string databaseName, CancellationToken cancellationToken);
}
