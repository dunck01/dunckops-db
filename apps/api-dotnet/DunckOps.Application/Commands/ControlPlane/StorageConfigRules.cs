using System.Text.RegularExpressions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Domain.Enums;

namespace DunckOps.Application.Commands.ControlPlane;

// Destination rules per provider. Returns a localized message for the first problem, or null.
public static class StorageConfigRules
{
    public static StorageProvider? Parse(string? provider) =>
        Enum.TryParse<StorageProvider>(provider?.Trim().Replace("_", ""), true, out var parsed) && Enum.IsDefined(parsed) ? parsed : null;

    public static string? Check(string? providerName, string? endpoint, string? bucket, string? accessKey, string? secret,
        string? hostKeyFingerprint, bool requireCredentials)
    {
        if (Parse(providerName) is not { } provider)
            return LocalizedText.Select("Provedor de storage desconhecido.", "Unknown storage provider.");
        if (endpoint?.Length > 500) return LocalizedText.Select("Endpoint deve ter no máximo 500 caracteres.", "Endpoint must contain at most 500 characters.");
        if (accessKey?.Length > 200) return LocalizedText.Select("Usuário/chave de acesso deve ter no máximo 200 caracteres.", "User/access key must contain at most 200 characters.");
        if (secret?.Length > 16384) return LocalizedText.Select("Segredo grande demais.", "Secret is too large.");
        string? Credentials(string accessLabelPt, string accessLabelEn) =>
            !requireCredentials ? null
            : string.IsNullOrWhiteSpace(accessKey) ? LocalizedText.Select($"{accessLabelPt} é obrigatório.", $"{accessLabelEn} is required.")
            : string.IsNullOrWhiteSpace(secret) ? LocalizedText.Select("O segredo de acesso é obrigatório.", "The access secret is required.")
            : null;
        switch (provider)
        {
            case StorageProvider.Local:
                // Local disk or NAS mounted under the backups volume: nothing to connect to.
                return null;
            case StorageProvider.Azure:
                if (string.IsNullOrWhiteSpace(bucket) || !Regex.IsMatch(bucket, @"\A[a-z0-9](?:[a-z0-9]|-(?=[a-z0-9])){2,62}\z"))
                    return LocalizedText.Select("Container Azure inválido: 3 a 63 letras minúsculas, números e hífens.", "Invalid Azure container: 3 to 63 lowercase letters, digits and hyphens.");
                if (requireCredentials && !Regex.IsMatch(accessKey ?? "", @"\A[a-z0-9]{3,24}\z"))
                    return LocalizedText.Select("Nome da conta Azure inválido: 3 a 24 letras minúsculas e números.", "Invalid Azure account name: 3 to 24 lowercase letters and digits.");
                if (!string.IsNullOrWhiteSpace(endpoint))
                {
                    try { StorageEndpoints.AzureServiceUri(endpoint, accessKey ?? ""); }
                    catch (ArgumentException ex) { return ex.Message; }
                }
                return Credentials("Nome da conta", "Account name");
            case StorageProvider.Sftp:
                try { StorageEndpoints.SftpEndpoint(endpoint); }
                catch (ArgumentException ex) { return ex.Message; }
                if (string.IsNullOrWhiteSpace(bucket) || !bucket.StartsWith('/') || bucket.Length > 500 ||
                    bucket.Split('/').Any(part => part is ".." or ".") || bucket.Any(char.IsControl))
                    return LocalizedText.Select("Informe o diretório base absoluto no servidor SFTP (ex.: /backups/dunckops).", "Enter the absolute base directory on the SFTP server (e.g. /backups/dunckops).");
                if (!StorageEndpoints.ValidHostKeyFingerprint(hostKeyFingerprint))
                    return LocalizedText.Select("Confirme a chave do host SFTP (SHA256:...). Use \"Ler chave do host\" e compare com o servidor.", "Confirm the SFTP host key (SHA256:...). Use \"Read host key\" and compare it with the server.");
                return Credentials("Usuário SFTP", "SFTP user");
            default:
                if (string.IsNullOrWhiteSpace(endpoint))
                    return LocalizedText.Select("Endpoint é obrigatório.", "Endpoint is required.");
                if (string.IsNullOrWhiteSpace(bucket) || bucket.Length > 63 || !Regex.IsMatch(bucket, "^[a-z0-9][a-z0-9.-]*[a-z0-9]$"))
                    return LocalizedText.Select("Bucket deve seguir as regras de nomenclatura S3.", "Bucket must follow S3 naming rules.");
                return Credentials("AccessKeyId", "AccessKeyId");
        }
    }
}
