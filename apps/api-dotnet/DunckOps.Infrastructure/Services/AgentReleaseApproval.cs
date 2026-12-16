using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using DunckOps.Application.Interfaces;
using Microsoft.Extensions.Configuration;

namespace DunckOps.Infrastructure.Services;

internal static class AgentReleaseApproval
{
    // Trust anchor shipped inside the signed API/Worker images (matches infra/offline/agent-release-public.pem).
    // AGENT_RELEASE_TRUSTED_KEYS adds keys; it cannot be used to replace this one silently.
    private static readonly IReadOnlyDictionary<string, string> BuiltInTrustedKeys = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["dunckops-release-2026"] = "-----BEGIN PUBLIC KEY-----\nMIIBojANBgkqhkiG9w0BAQEFAAOCAY8AMIIBigKCAYEAp5qip9GJGujwwsmyi+OM\ndVuRQ9XrIFTBFkNquDMsi8/liEZ98C+t0xiHKx8TRCgqwLlhNewY/sZCu5RAEZMX\nd+uoun85kDv5uIkAKw8k4IlfqCU4K32ocu/cUolBzNp53N6TIJf8Iu9sn7CLdfAh\n+/wW3auzt0I+I2h5cjQ/mxjygKERMpclMmPOPDgy3T/duQVCQJ9eoMaK6qzct3Ab\nurn1+MACc0EzJrmQEuiXNH0hK/DHD0ur8QlnP/TWQl5TWnKfax/fsZrLK4fZwmkI\n4GLhU1SuQK9qEAztmDeHmB1bQDFMTL6NZHqL1fMyF9yvNAk4Zjy1sguDvn+xQlpf\nxZsyAEg80mX2qbX7gF87E3bT/pp38hgmqyWxP9xL6dWOg6dSp9QksnHkmTobZbfB\nVmG9tMqhq4KoA54vXQ1T+ZQG2gE8Od+9ztVRcGZ4q64hacUwR05NsfK5QlDg/270\nHcv0MWOwO792atcCwie4MIG3cwJIlb6rcz8XgICEObnXAgMBAAE=\n-----END PUBLIC KEY-----",
    };

    internal static ApprovedAgentRelease? Resolve(IConfiguration cfg)
    {
        try
        {
            var path = cfg["AGENT_RELEASE_ENVELOPE_PATH"];
            // A release envelope that is absent falls back to the manual approval below (preloaded image only).
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) return VerifyEnvelope(path, cfg);
            var digest = cfg["AGENT_APPROVED_IMAGE_DIGEST"]?.Trim();
            var id = cfg["AGENT_APPROVED_IMAGE_ID"]?.Trim();
            var image = string.IsNullOrEmpty(digest) ? id : string.IsNullOrEmpty(id) ? digest : null;
            var version = cfg["AGENT_APPROVED_VERSION"]?.Trim();
            if (!ValidImage(image) || !ValidVersion(version) || cfg.GetValue<int>("AGENT_APPROVED_PROTOCOL_VERSION", 1) != 1) return null;
            // Manual approval supports preloaded images only. Automatic distribution requires signed provenance.
            var archive = cfg["AGENT_APPROVED_ARCHIVE_SHA256"];
            var bytes = cfg.GetValue<long?>("AGENT_APPROVED_ARCHIVE_BYTES");
            var expanded = cfg.GetValue<long?>("AGENT_APPROVED_EXPANDED_BYTES");
            if (archive == null && (bytes != null || expanded != null)) return null;
            if (archive != null && (!Regex.IsMatch(archive, @"\A[0-9a-f]{64}\z") || bytes is not (> 0 and <= 2147483648) || expanded is null || expanded < bytes || expanded > 17179869184)) return null;
            return new(image!, version!, false, ArchiveSha256: archive, ArchiveBytes: bytes, ExpandedBytes: expanded);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
    }

    private static ApprovedAgentRelease? VerifyEnvelope(string path, IConfiguration cfg)
    {
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path) || new FileInfo(path).Length > 32768 ||
            File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return null;
        using var envelope = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { MaxDepth = 4 });
        var e = envelope.RootElement;
        if (!Fields(e, "keyId", "payload", "signature")) return null;
        var keyId = e.GetProperty("keyId").GetString()!;
        if (!Regex.IsMatch(keyId, @"\A[a-zA-Z0-9_-]{1,64}\z")) return null;
        string? pem = null;
        if (!BuiltInTrustedKeys.TryGetValue(keyId, out pem))
        {
            using var keys = JsonDocument.Parse(cfg["AGENT_RELEASE_TRUSTED_KEYS"] ?? "{}");
            if (keys.RootElement.ValueKind == JsonValueKind.Object && keys.RootElement.TryGetProperty(keyId, out var configured)) pem = configured.GetString();
        }
        if (string.IsNullOrWhiteSpace(pem)) return null;
        var payload = Convert.FromBase64String(e.GetProperty("payload").GetString()!);
        if (payload.Length > 8192) return null;
        using var rsa = RSA.Create(); rsa.ImportFromPem(pem);
        if (rsa.KeySize < 3072 || !rsa.VerifyData(payload, Convert.FromBase64String(e.GetProperty("signature").GetString()!),
            HashAlgorithmName.SHA256, RSASignaturePadding.Pss)) return null;
        using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 2 });
        var p = document.RootElement;
        var archiveNames = new[] { "schema", "image", "version", "architecture", "protocolVersion", "issuedAtUtc", "expiresAtUtc", "archiveSha256", "archiveBytes", "expandedBytes" };
        if (!Fields(p, "schema", "image", "version", "architecture", "protocolVersion", "issuedAtUtc", "expiresAtUtc") && !Fields(p, archiveNames)) return null;
        var image = p.GetProperty("image").GetString(); var version = p.GetProperty("version").GetString();
        var architecture = p.GetProperty("architecture").GetString();
        var issued = p.GetProperty("issuedAtUtc").GetDateTime(); var expires = p.GetProperty("expiresAtUtc").GetDateTime();
        if (p.GetProperty("schema").GetInt32() != 1 || p.GetProperty("protocolVersion").GetInt32() != 1 ||
            !ValidImage(image) || !ValidVersion(version) || architecture is not ("amd64" or "arm64") ||
            issued.Kind != DateTimeKind.Utc || expires.Kind != DateTimeKind.Utc || issued > DateTime.UtcNow.AddMinutes(2) ||
            expires <= issued || expires - issued > TimeSpan.FromDays(90)) return null;
        var configuredId = cfg["AGENT_APPROVED_IMAGE_ID"]?.Trim(); var configuredDigest = cfg["AGENT_APPROVED_IMAGE_DIGEST"]?.Trim();
        if (!string.IsNullOrEmpty(configuredId) && configuredId != image || !string.IsNullOrEmpty(configuredDigest) && configuredDigest != image ||
            !string.IsNullOrEmpty(configuredId) && !string.IsNullOrEmpty(configuredDigest)) return null;
        // An expired but authentic envelope keeps the image approved for preloaded use only (no registry download).
        if (expires <= DateTime.UtcNow) return new(image!, version!, false);
        string? archive = null; long? archiveBytes = null; long? expandedBytes = null;
        if (p.TryGetProperty("archiveSha256", out var archiveField))
        {
            archive = archiveField.GetString(); archiveBytes = p.GetProperty("archiveBytes").GetInt64(); expandedBytes = p.GetProperty("expandedBytes").GetInt64();
            if (archive == null || !Regex.IsMatch(archive, @"\A[0-9a-f]{64}\z") || archiveBytes is not (> 0 and <= 2147483648) || expandedBytes < archiveBytes || expandedBytes > 17179869184) return null;
        }
        return new(image!, version!, cfg.GetValue<bool>("AGENT_ALLOW_APPROVED_IMAGE_DOWNLOAD") && image!.StartsWith("ghcr.io/", StringComparison.Ordinal),
            1, "signed", architecture, expires, archive, archiveBytes, expandedBytes);
    }
    private static bool Fields(JsonElement e, params string[] names) => e.ValueKind == JsonValueKind.Object &&
        e.EnumerateObject().Count() == names.Length && e.EnumerateObject().Select(x => x.Name).Distinct(StringComparer.Ordinal).Count() == names.Length &&
        e.EnumerateObject().All(x => names.Contains(x.Name, StringComparer.Ordinal));
    private static bool ValidImage(string? s) => s != null && Regex.IsMatch(s, @"\A(?:ghcr\.io/dunck01/dunckops-docker-agent@)?sha256:[0-9a-f]{64}\z");
    private static bool ValidVersion(string? s) => s != null && s.Length <= 32 && Regex.IsMatch(s, @"\A[0-9]+\.[0-9]+\.[0-9]+\z") && Version.TryParse(s, out _);
}
