using System;
using System.Collections.Generic;

namespace DunckOps.Application.Common.Helpers;

public record DetectedDatabaseConfigDto
{
    public string Engine { get; init; } = "postgresql";
    public string? DatabaseName { get; init; }
    public string? Username { get; init; }
    public string? Password { get; init; }
    public int Port { get; init; }
    public string? ConnectionString { get; init; }
    
    // Storage config detectada
    public string? StorageProvider { get; init; }
    public string? StorageEndpoint { get; init; }
    public string? StorageBucket { get; init; }
    public string? StoragePrefix { get; init; }
    public string? StorageRegion { get; init; }
    public string? StorageAccessKey { get; init; }
    public string? StorageSecretKey { get; init; }
    public bool HasStorageConfig { get; init; }
}

public static class DatabaseConfigDetector
{
    public static DetectedDatabaseConfigDto DetectFromEnv(IReadOnlyDictionary<string, string> env)
    {
        string engine = "postgresql";
        string? database = null;
        string? username = null;
        string? password = null;
        int port = 5432;

        if (env.ContainsKey("MONGO_INITDB_ROOT_USERNAME") || env.ContainsKey("MONGO_INITDB_ROOT_PASSWORD") || env.ContainsKey("MONGO_INITDB_DATABASE"))
        {
            engine = "mongodb";
            username = GetValue(env, "MONGO_INITDB_ROOT_USERNAME", "MONGO_USER") ?? "root";
            password = GetValue(env, "MONGO_INITDB_ROOT_PASSWORD", "MONGO_PASSWORD");
            database = GetValue(env, "MONGO_INITDB_DATABASE") ?? "admin";
            port = 27017;
        }
        else if (env.ContainsKey("MARIADB_ROOT_PASSWORD") || env.ContainsKey("MARIADB_DATABASE") || env.ContainsKey("MARIADB_USER"))
        {
            engine = "mariadb";
            username = GetValue(env, "MARIADB_USER") ?? "root";
            password = GetValue(env, "MARIADB_PASSWORD", "MARIADB_ROOT_PASSWORD");
            database = GetValue(env, "MARIADB_DATABASE") ?? "testdb";
            port = 3306;
        }
        else if (env.ContainsKey("MYSQL_ROOT_PASSWORD") || env.ContainsKey("MYSQL_DATABASE") || env.ContainsKey("MYSQL_USER"))
        {
            engine = "mysql";
            username = GetValue(env, "MYSQL_USER") ?? "root";
            password = GetValue(env, "MYSQL_PASSWORD", "MYSQL_ROOT_PASSWORD");
            database = GetValue(env, "MYSQL_DATABASE") ?? "testdb";
            port = 3306;
        }
        else if (env.ContainsKey("CASSANDRA_CLUSTER_NAME") || env.ContainsKey("CASSANDRA_DC") || env.ContainsKey("CASSANDRA_SEEDS") || env.ContainsKey("CASSANDRA_HOME"))
        {
            // Official image has no credential variables; the operator supplies the role explicitly.
            engine = "cassandra";
            port = 9042;
        }
        else
        {
            // 1. Detectar Postgres configs
            database = GetValue(env, "POSTGRES_DB", "DB_DATABASE", "DATABASE_NAME", "POSTGRES_DATABASE");
            username = GetValue(env, "POSTGRES_USER", "DB_USERNAME", "DATABASE_USER", "POSTGRES_USERNAME");
            password = GetValue(env, "POSTGRES_PASSWORD", "DB_PASSWORD", "DATABASE_PASSWORD");
            
            var portStr = GetValue(env, "DB_PORT", "POSTGRES_PORT");
            if (!string.IsNullOrEmpty(portStr) && int.TryParse(portStr, out var parsedPort))
            {
                port = parsedPort;
            }
        }

        // 2. Detectar Storage configs (R2 / S3)
        var accessKey = GetValue(env, "AWS_ACCESS_KEY_ID", "AWS_ACCESS_KEY", "R2_ACCESS_KEY_ID", "SPACES_ACCESS_KEY_ID");
        var secretKey = GetValue(env, "AWS_SECRET_ACCESS_KEY", "AWS_SECRET_KEY", "R2_SECRET_ACCESS_KEY", "SPACES_SECRET_ACCESS_KEY");
        var endpoint = GetValue(env, "AWS_ENDPOINT", "AWS_ENDPOINT_URL", "WALG_S3_ENDPOINT", "R2_ENDPOINT_URL");
        var region = GetValue(env, "AWS_REGION", "AWS_DEFAULT_REGION", "R2_REGION");
        
        var s3Prefix = GetValue(env, "WALG_S3_PREFIX", "WALE_S3_PREFIX", "WALG_FILE_PREFIX");

        string? bucket = null;
        string? prefix = null;
        string? provider = null;

        if (!string.IsNullOrEmpty(s3Prefix))
        {
            try
            {
                if (s3Prefix.StartsWith("s3://", StringComparison.OrdinalIgnoreCase))
                {
                    var cleanPrefix = s3Prefix[5..]; // remove "s3://"
                    var firstSlashIdx = cleanPrefix.IndexOf('/');
                    if (firstSlashIdx > 0)
                    {
                        bucket = cleanPrefix[..firstSlashIdx];
                        prefix = cleanPrefix[(firstSlashIdx + 1)..].TrimEnd('/');
                    }
                    else
                    {
                        bucket = cleanPrefix;
                        prefix = string.Empty;
                    }
                }
                else if (s3Prefix.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
                {
                    provider = "Local";
                    var cleanPrefix = s3Prefix[7..];
                    bucket = "local-backups";
                    prefix = cleanPrefix.TrimEnd('/');
                }
            }
            catch
            {
                // Ignora erros de parse
            }
        }

        // Tentar inferir provider a partir do endpoint
        if (provider == null && !string.IsNullOrEmpty(endpoint))
        {
            if (endpoint.Contains("cloudflarestorage.com", StringComparison.OrdinalIgnoreCase))
            {
                provider = "CloudflareR2";
            }
            else if (endpoint.Contains("amazonaws.com", StringComparison.OrdinalIgnoreCase))
            {
                provider = "AWS";
            }
            else
            {
                provider = "CustomS3";
            }
        }

        // Se encontrou prefixo S3 mas o provider não foi inferido
        if (provider == null && !string.IsNullOrEmpty(s3Prefix))
        {
            provider = "CustomS3";
        }

        var hasStorage = !string.IsNullOrEmpty(bucket) && (!string.IsNullOrEmpty(accessKey) || provider == "Local");

        // Monta uma connection string sugerida (default host é localhost, mas o usuário pode editar)
        string? connectionString = null;
        if (!string.IsNullOrEmpty(username))
        {
            var escapedUser = Uri.EscapeDataString(username);
            var escapedPass = !string.IsNullOrEmpty(password) ? Uri.EscapeDataString(password) : "";
            connectionString = engine switch
            {
                "mongodb" => $"mongodb://{escapedUser}:{escapedPass}@localhost:{port}/{database ?? "admin"}?authSource=admin",
                "mariadb" => $"mariadb://{escapedUser}:{escapedPass}@localhost:{port}/{database ?? "testdb"}",
                "mysql" => $"mysql://{escapedUser}:{escapedPass}@localhost:{port}/{database ?? "testdb"}",
                _ => $"postgresql://{escapedUser}:{escapedPass}@localhost:{port}/{database ?? "postgres"}"
            };
        }

        return new DetectedDatabaseConfigDto
        {
            Engine = engine,
            DatabaseName = database,
            Username = username,
            Password = password,
            Port = port,
            ConnectionString = connectionString,
            StorageProvider = provider,
            StorageEndpoint = endpoint,
            StorageBucket = bucket,
            StoragePrefix = prefix,
            StorageRegion = region,
            StorageAccessKey = accessKey,
            StorageSecretKey = secretKey,
            HasStorageConfig = hasStorage
        };
    }

    private static string? GetValue(IReadOnlyDictionary<string, string> env, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (env.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val))
            {
                return val.Trim();
            }
        }
        return null;
    }
}
