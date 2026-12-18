using System;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Application.Interfaces;
using Microsoft.Extensions.Configuration;

namespace DunckOps.Application.Common.Helpers;

public static class StorageFallbackHelper
{
    public static bool IsLocalEnvironmentEnabled(IConfiguration? configuration)
    {
        if (configuration is null) return true;
        
        var localEnabledStr = configuration["LOCAL_ENVIRONMENT_ENABLED"];
        if (string.IsNullOrEmpty(localEnabledStr))
        {
            return true; // Habilitado por padrão para ser plug-and-play na VPS!
        }
        return localEnabledStr.Equals("true", StringComparison.OrdinalIgnoreCase);
    }

    public static string ResolveRuntimeStorageEndpoint(string? endpoint, IConfiguration? configuration)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return GetLocalMinioInternalEndpoint(configuration);
        }

        if (IsLocalEnvironmentEnabled(configuration)
            && (endpoint.Contains("localhost", StringComparison.OrdinalIgnoreCase)
                || endpoint.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase)))
        {
            return GetLocalMinioInternalEndpoint(configuration);
        }

        return endpoint;
    }

    private static string GetLocalMinioInternalEndpoint(IConfiguration? configuration)
    {
        return configuration?["LOCAL_MINIO_INTERNAL_ENDPOINT"] ?? "http://minio:9000";
    }

    public const string BundledMinioName = "MinIO local";
    public const string DefaultLocalDiskName = "Disco local";

    // The bundled MinIO only exists on installations created before it became optional; they keep its credentials in .env.
    public static bool IsBundledMinioEnabled(IConfiguration? configuration)
        => IsLocalEnvironmentEnabled(configuration)
           && !string.IsNullOrWhiteSpace(configuration?["LOCAL_MINIO_ACCESS_KEY"])
           && !string.IsNullOrWhiteSpace(configuration?["LOCAL_MINIO_SECRET_KEY"]);

    // A project's automatic destination: the bundled MinIO where it exists, otherwise the local backups volume (/backups).
    public static StorageConfig GetDefaultStorage(
        Guid companyId,
        Guid projectId,
        string databaseName,
        IConfiguration configuration,
        IEncryptionService encryptionService)
    {
        if (IsBundledMinioEnabled(configuration))
        {
            return GetLocalMinioFallback(companyId, projectId, databaseName, configuration, encryptionService);
        }

        Secret Empty(string name) => new()
        {
            CompanyId = companyId,
            Name = name,
            EncryptedValue = encryptionService.Encrypt(""),
            Provider = SecretProvider.Local
        };

        return new StorageConfig
        {
            CompanyId = companyId,
            ProjectId = projectId,
            Name = DefaultLocalDiskName,
            Provider = StorageProvider.Local,
            Endpoint = "",
            Bucket = "local",
            Region = "",
            Prefix = "dunckops",
            AccessKeySecret = Empty("storage-local-disk-access-key"),
            SecretKeySecret = Empty("storage-local-disk-secret-key"),
            Status = HealthStatus.Unknown,
            LastTestedAt = null
        };
    }

    public static StorageConfig GetLocalMinioFallback(
        Guid companyId,
        Guid projectId,
        string databaseName,
        IConfiguration configuration,
        IEncryptionService encryptionService)
    {
        var accessKeySecret = new Secret
        {
            CompanyId = companyId,
            Name = "storage-local-access-key",
            EncryptedValue = encryptionService.Encrypt(configuration["LOCAL_MINIO_ACCESS_KEY"] ?? "minioadmin"),
            Provider = SecretProvider.Local
        };
        
        var secretKeySecret = new Secret
        {
            CompanyId = companyId,
            Name = "storage-local-secret-key",
            EncryptedValue = encryptionService.Encrypt(configuration["LOCAL_MINIO_SECRET_KEY"] ?? "minioadmin123"),
            Provider = SecretProvider.Local
        };

        return new StorageConfig
        {
            CompanyId = companyId,
            ProjectId = projectId,
            Name = BundledMinioName,
            Provider = StorageProvider.Minio,
            Endpoint = configuration["LOCAL_MINIO_ENDPOINT"] ?? GetLocalMinioInternalEndpoint(configuration),
            Bucket = configuration["LOCAL_MINIO_BUCKET"] ?? "pitr-local",
            Region = "us-east-1",
            Prefix = "backups",
            AccessKeySecret = accessKeySecret,
            SecretKeySecret = secretKeySecret,
            Status = HealthStatus.Healthy,
            LastTestedAt = DateTime.UtcNow
        };
    }
}
