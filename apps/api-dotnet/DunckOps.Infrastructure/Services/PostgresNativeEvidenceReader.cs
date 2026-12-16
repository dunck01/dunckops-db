using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DunckOps.Infrastructure.Services;

// Deliberately no coverage evaluator here. All outputs remain observations.
internal static class PostgresNativeEvidenceReader
{
    internal const string CollectorVersion = "pg-native-observation-v3";
    internal const int MaximumMetadataBytes = 256 * 1024;
    internal const int LongHeaderBytes = 40;

    internal sealed record Digest(long Size, string Sha256, byte[] Prefix, bool CaptureComplete);
    internal sealed record BaseObservation(string State, string? ReasonCode, string? SystemIdentifier = null,
        int? PgVersion = null, long? Timeline = null, string? StartLsn = null, string? FinishLsn = null);
    internal sealed record WalObservation(string State, string? ReasonCode, string? SystemIdentifier = null,
        int? PgMajor = null, long? Timeline = null, long? SegmentBytes = null, string? PageAddressLsn = null);

    // Hash and bounded capture use the SAME stream, never a second GET of mutable bytes.
    internal static async Task<Digest> ReadAsync(Stream stream, int captureBytes, CancellationToken ct)
    {
        if (captureBytes is < 0 or > MaximumMetadataBytes) throw new ArgumentOutOfRangeException(nameof(captureBytes));
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var prefix = new MemoryStream();
        var buffer = new byte[64 * 1024];
        long size = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) != 0)
        {
            hash.AppendData(buffer, 0, read);
            if (prefix.Length < captureBytes)
                prefix.Write(buffer, 0, Math.Min(read, captureBytes - (int)prefix.Length));
            size = checked(size + read);
        }
        return new(size, Convert.ToHexStringLower(hash.GetHashAndReset()), prefix.ToArray(), size <= captureBytes);
    }

    internal static bool IsMetadataObject(string key, string backupName) =>
        key.EndsWith($"/basebackups_005/{backupName}/metadata.json", StringComparison.Ordinal) ||
        key.EndsWith($"/basebackups_005/{backupName}_backup_stop_sentinel.json", StringComparison.Ordinal);

    internal static BaseObservation ReadBase(string backupName, byte[]? metadata, byte[]? sentinel)
    {
        // This slice supports full WAL-G names only. Never infer a delta dependency chain.
        if (backupName.Length > 128 || !Regex.IsMatch(backupName, @"\Abase_[0-9A-F]{24}(?:_[0-9A-F]{1,16})?\z",
                RegexOptions.CultureInvariant | RegexOptions.NonBacktracking))
            return new("unsupported", "backup_name_unsupported");
        if (metadata is null || sentinel is null) return new("pending", "metadata_missing_or_over_limit");
        try
        {
            using var m = ParseObject(metadata);
            using var s = ParseObject(sentinel);
            var meta = m.RootElement;
            var stop = s.RootElement;
            foreach (var field in new[] { "DeltaLSN", "DeltaFrom", "DeltaFullName", "DeltaCount", "DeltaFromLSN" })
                if (stop.TryGetProperty(field, out var delta) && delta.ValueKind != JsonValueKind.Null)
                    return new("unsupported", "incremental_backup_unsupported");
            if (stop.TryGetProperty("Version", out var version) && version.GetInt32() is not (1 or 2))
                return new("unsupported", "sentinel_version_unsupported");
            if (!meta.TryGetProperty("system_identifier", out var system) || system.ValueKind == JsonValueKind.Null ||
                !stop.TryGetProperty("SystemIdentifier", out var stopSystem) || stopSystem.ValueKind == JsonValueKind.Null)
                return new("pending", "system_identifier_missing");
            var sysid = system.GetUInt64();
            var start = meta.GetProperty("start_lsn").GetUInt64();
            var finish = meta.GetProperty("finish_lsn").GetUInt64();
            var pgVersion = meta.GetProperty("pg_version").GetInt32();
            if (sysid == 0 || start == 0 || finish <= start ||
                sysid != stopSystem.GetUInt64() || start != stop.GetProperty("LSN").GetUInt64() ||
                finish != stop.GetProperty("FinishLSN").GetUInt64() || pgVersion != stop.GetProperty("PgVersion").GetInt32())
                return new("invalid", "backup_metadata_mismatch");
            // Same majors the runtime catalog offers; a newer major stays visibly unsupported until its WAL-G metadata is validated.
            if (pgVersion / 10000 is < 14 or > 19) return new("unsupported", "postgres_version_unsupported");
            var timeline = uint.Parse(backupName.AsSpan(5, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (timeline == 0) return new("invalid", "timeline_invalid");
            // WAL-G versions may omit Start/EndWalFileName. Optional names are
            // cross-checked, but their absence is not inferred as a mismatch.
            foreach (var field in new[] { "StartWalFileName", "EndWalFileName" })
            {
                if (!stop.TryGetProperty(field, out var property) || property.ValueKind == JsonValueKind.Null) continue;
                var name = property.GetString();
                if (name is null || !IsWalName(name) ||
                    uint.Parse(name.AsSpan(0, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture) != timeline)
                    return new("invalid", "backup_timeline_mismatch");
            }
            // No segment size, redo/checkpoint proof or commit time is invented from this JSON.
            return new("metadata_observed", null, sysid.ToString(CultureInfo.InvariantCulture), pgVersion,
                timeline, FormatLsn(start), FormatLsn(finish));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
        {
            // Do not persist the exception: JSON may contain user_data or credentials.
            return new("invalid", "backup_metadata_invalid");
        }
    }

    internal static WalObservation ReadWal(string objectKey, Digest digest)
    {
        var name = objectKey[(objectKey.LastIndexOf('/') + 1)..];
        // Compressed/encrypted/partial formats need a bounded native decoder in a later slice.
        if (!IsWalName(name)) return new("unsupported", "wal_encoding_unsupported");
        var h = digest.Prefix.AsSpan();
        if (h.Length < LongHeaderBytes) return new("invalid", "wal_header_truncated");
        var magic = BinaryPrimitives.ReadUInt16LittleEndian(h);
        var major = magic switch { 0xD110 => 15, 0xD116 => 17, 0xD118 => 18, _ => 0 };
        if (major == 0) return new("unsupported", "wal_layout_unsupported");
        var flags = BinaryPrimitives.ReadUInt16LittleEndian(h[2..]);
        var timeline = BinaryPrimitives.ReadUInt32LittleEndian(h[4..]);
        var address = BinaryPrimitives.ReadUInt64LittleEndian(h[8..]);
        var sysid = BinaryPrimitives.ReadUInt64LittleEndian(h[24..]);
        var segmentBytes = BinaryPrimitives.ReadUInt32LittleEndian(h[32..]);
        var blockBytes = BinaryPrimitives.ReadUInt32LittleEndian(h[36..]);
        if ((flags & 2) == 0 || (flags & ~15) != 0 || timeline == 0 || sysid == 0 || blockBytes != 8192 ||
            segmentBytes is < 1024 * 1024 or > 1024 * 1024 * 1024 ||
            (segmentBytes & (segmentBytes - 1)) != 0 || digest.Size != segmentBytes)
            return new("invalid", "wal_header_invalid");
        var nameTimeline = uint.Parse(name.AsSpan(0, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var log = uint.Parse(name.AsSpan(8, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var segment = uint.Parse(name.AsSpan(16, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        if (segment >= 0x1_0000_0000UL / segmentBytes || timeline != nameTimeline ||
            address != ((ulong)log << 32) + (ulong)segment * segmentBytes)
            return new("invalid", "wal_name_header_mismatch");
        // Header only: the rest of the segment has NOT undergone record/CRC/replay validation.
        return new("header_observed", null, sysid.ToString(CultureInfo.InvariantCulture), major,
            timeline, segmentBytes, FormatLsn(address));
    }

    private static bool IsWalName(string name) => name.Length == 24 && name.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');
    private static string FormatLsn(ulong value) => string.Create(CultureInfo.InvariantCulture, $"{value >> 32:X}/{value & uint.MaxValue:X}");

    private static JsonDocument ParseObject(byte[] bytes)
    {
        if (bytes.Length > MaximumMetadataBytes) throw new JsonException();
        var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
        try
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException();
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in doc.RootElement.EnumerateObject())
                if (!names.Add(property.Name)) throw new JsonException();
            return doc;
        }
        catch { doc.Dispose(); throw; }
    }
}
