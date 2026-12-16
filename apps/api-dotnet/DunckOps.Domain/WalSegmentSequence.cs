using System.Globalization;

namespace DunckOps.Domain;

public static class WalSegmentSequence
{
    public const long DefaultWalSegmentSizeBytes = 16L * 1024 * 1024;
    public const int DefaultSegmentsPerLog = (int)(0x1_0000_0000L / DefaultWalSegmentSizeBytes);

    private static readonly string[] CompressionSuffixes = [".lz4", ".gz", ".zst", ".br", ".lzo"];

    public static bool TryParseObjectKey(string? objectKey, out uint timeline, out ulong segmentIndex, out string fileName)
    {
        timeline = 0;
        segmentIndex = 0;
        fileName = string.Empty;

        if (string.IsNullOrWhiteSpace(objectKey))
        {
            return false;
        }

        var normalized = objectKey.Replace('\\', '/');
        var slash = normalized.LastIndexOf('/');
        fileName = slash >= 0 ? normalized[(slash + 1)..] : normalized;
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        var name = fileName;
        foreach (var suffix in CompressionSuffixes)
        {
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                name = name[..^suffix.Length];
            }
        }

        if (name.EndsWith(".history", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".backup", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".partial", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (name.Length != 24)
        {
            return false;
        }

        foreach (var character in name)
        {
            if (!Uri.IsHexDigit(character))
            {
                return false;
            }
        }

        timeline = uint.Parse(name.AsSpan(0, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var logId = uint.Parse(name.AsSpan(8, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var segment = uint.Parse(name.AsSpan(16, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        segmentIndex = ((ulong)logId * (ulong)DefaultSegmentsPerLog) + segment;
        return true;
    }

    public static string FormatFileName(uint timeline, ulong segmentIndex)
    {
        var logId = segmentIndex / (ulong)DefaultSegmentsPerLog;
        var segment = segmentIndex % (ulong)DefaultSegmentsPerLog;
        return $"{timeline:X8}{logId:X8}{segment:X8}";
    }
}
