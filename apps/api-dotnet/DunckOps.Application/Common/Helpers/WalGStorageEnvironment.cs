using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;

namespace DunckOps.Application.Common.Helpers;

// WAL-G destination for Azure Blob and SFTP storages. S3-compatible and local storages keep their existing builders.
public static class WalGStorageEnvironment
{
    public static bool IsNonS3Remote(StorageConfig? storage) => storage?.Provider is StorageProvider.Azure or StorageProvider.Sftp;

    // relativePrefix: "<storage prefix>/<database>" (or the custom backup prefix) inside the container/base directory.
    public static Dictionary<string, string> Build(StorageConfig storage, string relativePrefix, Func<string, string> decrypt)
    {
        if (storage.AccessKeySecret is null || storage.SecretKeySecret is null)
            throw new BusinessException(LocalizedText.Select("Credenciais do storage não configuradas.", "Storage credentials are not configured."), "storage.credentials_missing");
        var access = decrypt(storage.AccessKeySecret.EncryptedValue);
        var secret = decrypt(storage.SecretKeySecret.EncryptedValue);
        var path = relativePrefix.Trim('/');
        switch (storage.Provider)
        {
            case StorageProvider.Azure:
            {
                var env = new Dictionary<string, string>
                {
                    ["WALG_AZ_PREFIX"] = $"azure://{storage.Bucket}/{path}",
                    ["AZURE_STORAGE_ACCOUNT"] = access,
                    ["AZURE_STORAGE_ACCESS_KEY"] = secret,
                };
                if (!string.IsNullOrWhiteSpace(storage.Endpoint))
                {
                    // WAL-G addresses Azure by account + endpoint suffix (sovereign clouds); arbitrary endpoints are not supported.
                    var host = StorageEndpoints.AzureServiceUri(storage.Endpoint, access).Host;
                    var marker = $"{access}.blob.";
                    if (!host.StartsWith(marker, StringComparison.OrdinalIgnoreCase))
                        throw new BusinessException(LocalizedText.Select(
                            "O WAL-G aceita Azure só no formato <conta>.blob.<sufixo>. Use o endpoint público ou o de uma nuvem soberana.",
                            "WAL-G accepts Azure only as <account>.blob.<suffix>. Use the public endpoint or a sovereign cloud endpoint."), "storage.azure_endpoint_unsupported");
                    env["AZURE_ENDPOINT_SUFFIX"] = host[marker.Length..];
                }
                return env;
            }
            case StorageProvider.Sftp:
            {
                // shortcut: WAL-G's SSH storage takes a password or a key file path; private keys would need a file inside the database container.
                if (secret.Contains("PRIVATE KEY", StringComparison.Ordinal))
                    throw new BusinessException(LocalizedText.Select(
                        "Para PostgreSQL, o storage SFTP precisa de usuário e senha (o WAL-G não recebe chave privada aqui).",
                        "For PostgreSQL, the SFTP storage needs a user and password (WAL-G does not take a private key here)."), "storage.sftp_key_unsupported_for_walg");
                var (host, port) = StorageEndpoints.SftpEndpoint(storage.Endpoint);
                var baseDirectory = (storage.Bucket ?? "").Trim('/');
                return new Dictionary<string, string>
                {
                    ["WALG_SSH_PREFIX"] = $"ssh://{host}/{(baseDirectory.Length == 0 ? path : $"{baseDirectory}/{path}")}",
                    ["SSH_PORT"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["SSH_USERNAME"] = access,
                    ["SSH_PASSWORD"] = secret,
                };
            }
            default:
                throw new InvalidOperationException("Not an Azure or SFTP storage.");
        }
    }
}
