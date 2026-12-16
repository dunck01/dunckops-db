using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Runtime.Versioning;
using DunckOps.Domain;
using DunckOps.Infrastructure.Services;

[SupportedOSPlatform("linux")]
internal static class Program
{
    private const string RunId = "pg-native-observation-20261110-v1";
    private const string PrivateRoot = "/tmp/opencode/pg-native-evidence-validation";
    private const string SyntheticName = "base_000000010000000000000001";
    private static readonly List<CaseResult> Results = [];
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };

    private sealed record CaseResult(string Name, string Status, string? ErrorType = null, string? ReasonCode = null);
    private sealed record Config(string RunId, string SystemIdentifier,
        int PgMajor, long Timeline, long SegmentBytes, string WalName, string BackupName,
        string MetadataFile, string SentinelFile, string WalFile);
    private sealed record ArchivePin(string Name, string Sha256, long SizeBytes);
    private sealed record ArchivePreparation(string RunId, string MetadataSha256, string SentinelSha256, ArchivePin[] Archives);
    private sealed record ArchiveCopy(string Name, string EncodedFile, string RawFile);
    private sealed record ArchiveIndex(string RunId, ArchiveCopy[] Files);

    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--archive-check") return await ArchiveCheck(args[1]);
        Config? config = null;
        object? nativeRange = null;
        try
        {
            // The old mutating entry point is deliberately retired. No DB
            // connection, subprocess or persistence operation exists here.
            Require(OperatingSystem.IsLinux() && args.Length == 2 && args[0] == "--read-only" &&
                string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("E2E_ALLOW_MUTATIONS")));
            config = JsonSerializer.Deserialize<Config>(ReadPrivate(args[1]), JsonOptions) ?? throw new InvalidOperationException();
            Require(config.RunId == RunId);
            Require(config.PgMajor == 15 && config.SegmentBytes == 16 * 1024 * 1024 && config.Timeline > 0);
            await Readers();
            await Continuity();
            var metadata = ReadPrivate(config.MetadataFile);
            var sentinel = ReadPrivate(config.SentinelFile);
            var wal = ReadPrivate(config.WalFile, 64 * 1024 * 1024);
            await Check("native-walg-metadata", () =>
            {
                var observed = PostgresNativeEvidenceReader.ReadBase(config.BackupName, metadata, sentinel);
                Require(observed.State == "metadata_observed" && observed.SystemIdentifier == config.SystemIdentifier &&
                    observed.PgVersion / 10000 == config.PgMajor && observed.Timeline == config.Timeline);
                return Task.CompletedTask;
            });
            var digest = await Digest(wal, 40);
            await Check("native-postgresql-wal-header", () =>
            {
                var observed = PostgresNativeEvidenceReader.ReadWal(config.WalName, digest);
                Require(observed.State == "header_observed" && observed.SystemIdentifier == config.SystemIdentifier &&
                    observed.PgMajor == config.PgMajor && observed.Timeline == config.Timeline && observed.SegmentBytes == config.SegmentBytes);
                return Task.CompletedTask;
            });
            if (!Results.Any(x => x.Status != "PASSOU"))
            {
                var b = PostgresNativeEvidenceReader.ReadBase(config.BackupName, metadata, sentinel);
                var w = PostgresNativeEvidenceReader.ReadWal(config.WalName, digest);
                var observation = PostgresNativeWalContinuity.Assess(b.SystemIdentifier, b.PgVersion / 10000, b.Timeline, b.StartLsn, b.FinishLsn,
                    [new(w.SystemIdentifier!, w.PgMajor!.Value, w.Timeline!.Value, w.SegmentBytes!.Value, w.PageAddressLsn!)]);
                Results.Add(new("native-base-range-header-distribution", observation.Status == "headers_contiguous" ? "PASSOU" : "BLOQUEADO", ReasonCode: observation.ReasonCode));
                Require(!observation.RecoveryProven && !observation.TemporalRecoveryProven);
                RemotePostgresWalCoverage.TryParseLsn(b.StartLsn, out var start);
                RemotePostgresWalCoverage.TryParseLsn(b.FinishLsn, out var finish);
                var size = (ulong)config.SegmentBytes;
                var first = start / size; var last = (finish - 1) / size;
                Require(last >= first && last - first < 16);
                var files = new List<string>();
                var perLog = 0x1_0000_0000UL / size;
                for (var index = first; index <= last; index++)
                    files.Add(string.Create(CultureInfo.InvariantCulture, $"{config.Timeline:X8}{index / perLog:X8}{index % perLog:X8}"));
                nativeRange = new { startLsn = b.StartLsn, finishLsn = b.FinishLsn, timeline = config.Timeline, files };
            }
        }
        catch (Exception ex)
        {
            Results.Add(new("validation-runner", "FALHOU", ex.GetType().Name));
        }
        Results.Add(new("persistence-end-to-end", "BLOQUEADO", ReasonCode: "not_executed_no_writes_authorized"));
        Results.Add(new("temporal-recovery-101", "BLOQUEADO", ReasonCode: "restore_required_not_read_only"));
        Console.WriteLine("SANITIZED_REPORT_JSON=" + JsonSerializer.Serialize(new { runId = RunId, scope = "read-only-reconciliation",
            stageApproved = false, pitrApproved = false, persistenceValidated = false, nativeRange, cases = Results }, JsonOptions));
        return Results.Any(x => x.Status == "FALHOU") || config is null ? 1 : 0;
    }

    // Reuses the native reader on copied bytes, not on a provider name or a
    // successful decoder exit code. No SQL, persistence or restore is reachable.
    private static async Task<int> ArchiveCheck(string indexFile)
    {
        object? nativeRange = null;
        try
        {
            Require(OperatingSystem.IsLinux() && string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("E2E_ALLOW_MUTATIONS")));
            var stage = PrivateRoot + "/archive-stage-20261110-v1";
            Require(indexFile == stage + "/index.private.json");
            var prep = JsonSerializer.Deserialize<ArchivePreparation>(ReadPrivate(PrivateRoot + "/archive-preparation.json"), JsonOptions)!;
            var index = JsonSerializer.Deserialize<ArchiveIndex>(ReadPrivate(indexFile), JsonOptions)!;
            var cfg = JsonSerializer.Deserialize<Config>(ReadPrivate(PrivateRoot + "/component-config.private.json"), JsonOptions)!;
            Require(prep.RunId == RunId && index.RunId == RunId && cfg.RunId == RunId && cfg.SegmentBytes == 16 * 1024 * 1024);
            Require(prep.Archives.Length is > 0 and <= 16 && index.Files.Length == prep.Archives.Length);
            var metadata = ReadPrivate(PrivateRoot + "/native-metadata.private.json");
            var sentinel = ReadPrivate(PrivateRoot + "/native-sentinel.private.json");
            Require(Hash(metadata) == prep.MetadataSha256 && Hash(sentinel) == prep.SentinelSha256);
            var b = PostgresNativeEvidenceReader.ReadBase(cfg.BackupName, metadata, sentinel);
            Require(b.State == "metadata_observed" && b.SystemIdentifier == cfg.SystemIdentifier && b.Timeline == cfg.Timeline && b.PgVersion / 10000 == cfg.PgMajor);
            RemotePostgresWalCoverage.TryParseLsn(b.StartLsn, out var start);
            RemotePostgresWalCoverage.TryParseLsn(b.FinishLsn, out var finish);
            var size = (ulong)cfg.SegmentBytes;
            var first = start / size; var last = (finish - 1) / size;
            Require(finish > start && last >= first && last - first < 16);
            var names = new List<string>();
            for (var n = first; n <= last; n++) names.Add(string.Create(CultureInfo.InvariantCulture, $"{cfg.Timeline:X8}{n / (0x1_0000_0000UL / size):X8}{n % (0x1_0000_0000UL / size):X8}"));
            Require(prep.Archives.Select(x => x.Name).SequenceEqual(names) && index.Files.Select(x => x.Name).SequenceEqual(names));
            var headers = new List<PostgresNativeWalContinuity.WalHeader>();
            for (var i = 0; i < names.Count; i++)
            {
                var pin = prep.Archives[i]; var copy = index.Files[i];
                Require(pin.SizeBytes is > 0 and <= 32 * 1024 * 1024 && pin.Sha256.Length == 64);
                Require(copy.EncodedFile == stage + "/encoded/" + names[i] + ".lz4" && copy.RawFile == stage + "/raw/" + names[i]);
                await Check($"archive-pinned-bytes-and-native-header-{i + 1}", async () =>
                {
                    var encoded = ReadPrivate(copy.EncodedFile, 32 * 1024 * 1024);
                    Require(encoded.Length == pin.SizeBytes && Hash(encoded) == pin.Sha256);
                    var bytes = ReadPrivate(copy.RawFile, cfg.SegmentBytes);
                    var digest = await Digest(bytes, 40);
                    var h = PostgresNativeEvidenceReader.ReadWal(copy.Name, digest);
                    Require(h.State == "header_observed" && h.SystemIdentifier == b.SystemIdentifier && h.PgMajor == cfg.PgMajor &&
                        h.Timeline == b.Timeline && h.SegmentBytes == cfg.SegmentBytes);
                    headers.Add(new(h.SystemIdentifier!, h.PgMajor!.Value, h.Timeline!.Value, h.SegmentBytes!.Value, h.PageAddressLsn!));
                });
            }
            if (Results.All(x => x.Status == "PASSOU"))
            {
                await Check("archive-declared-range-header-distribution", () =>
                {
                    var a = PostgresNativeWalContinuity.Assess(b.SystemIdentifier, b.PgVersion / 10000, b.Timeline, b.StartLsn, b.FinishLsn, headers);
                    Require(a.Status == "headers_contiguous" && !a.RecoveryProven && !a.TemporalRecoveryProven);
                    return Task.CompletedTask;
                });
                nativeRange = new { startLsn = b.StartLsn, finishLsn = b.FinishLsn, timeline = b.Timeline, files = names };
            }
        }
        catch (Exception ex) { Results.Add(new("archive-component", "FALHOU", ex.GetType().Name)); }
        Console.WriteLine("SANITIZED_ARCHIVE_REPORT_JSON=" + JsonSerializer.Serialize(new { runId = RunId, stageApproved = false,
            pitrApproved = false, productionCatalogBindingProven = false, nativeRange, cases = Results }, JsonOptions));
        return Results.Any(x => x.Status == "FALHOU") ? 1 : 0;
    }

    private static async Task Readers()
    {
        var pair = BaseJson();
        await Check("json-valid-observation-not-coverage", () =>
        {
            var o = PostgresNativeEvidenceReader.ReadBase(SyntheticName, pair.Meta, pair.Stop);
            Require(o.State == "metadata_observed" && o.SystemIdentifier == ulong.MaxValue.ToString(CultureInfo.InvariantCulture) && o.StartLsn == "FFFFFFFF/FFFFFC00");
            return Task.CompletedTask;
        });
        foreach (var (name, meta, stop, state, code) in new (string, byte[]?, byte[]?, string, string?)[]
        {
            ("json-missing", null, pair.Stop, "pending", "metadata_missing_or_over_limit"),
            ("json-malformed", Encoding.UTF8.GetBytes("{"), pair.Stop, "invalid", "backup_metadata_invalid"),
            ("json-over-limit", new byte[PostgresNativeEvidenceReader.MaximumMetadataBytes + 1], pair.Stop, "invalid", "backup_metadata_invalid"),
            ("json-duplicate-field", Encoding.UTF8.GetBytes("{\"pg_version\":150000,\"pg_version\":170000}"), pair.Stop, "invalid", "backup_metadata_invalid"),
            ("json-depth-limit", Encoding.UTF8.GetBytes("{\"x\":" + new string('[', 20) + "0" + new string(']', 20) + "}"), pair.Stop, "invalid", "backup_metadata_invalid"),
            ("json-system-id-mismatch", Replace(pair.Meta, "18446744073709551615", "18446744073709551614"), pair.Stop, "invalid", "backup_metadata_mismatch"),
            ("json-uint64-overflow", Replace(pair.Meta, "18446744073709551615", "18446744073709551616"), pair.Stop, "invalid", "backup_metadata_invalid"),
            ("json-identity-missing", Replace(pair.Meta, "18446744073709551615", "null"), pair.Stop, "pending", "system_identifier_missing"),
            ("json-timeline-mismatch", pair.Meta, Replace(pair.Stop, "000000010000000000000001", "000000020000000000000001"), "invalid", "backup_timeline_mismatch"),
            ("json-omitted-wal-names-observed", pair.Meta, RemoveProperties(pair.Stop, "StartWalFileName", "EndWalFileName"), "metadata_observed", null),
            ("json-incremental-rejected", pair.Meta, AddProperty(pair.Stop, "DeltaFrom", "base_other"), "unsupported", "incremental_backup_unsupported"),
            ("json-unknown-version", pair.Meta, Replace(pair.Stop, "\"Version\":2", "\"Version\":99"), "unsupported", "sentinel_version_unsupported")
        })
            await Check(name, () => { var o = PostgresNativeEvidenceReader.ReadBase(SyntheticName, meta, stop); Require(o.State == state && o.ReasonCode == code && (state == "metadata_observed" ? o.SystemIdentifier is not null && o.StartLsn is not null : o.SystemIdentifier is null && o.StartLsn is null)); return Task.CompletedTask; });
        await Check("json-unpinned-name-rejected", () => { Require(PostgresNativeEvidenceReader.ReadBase("latest", pair.Meta, pair.Stop).State == "unsupported"); return Task.CompletedTask; });
        await Check("stream-hash-capture-same-bytes", async () =>
        {
            var bytes = Encoding.UTF8.GetBytes(new string('a', 100_000));
            var d = await Digest(bytes, 40);
            Require(d.Size == bytes.Length && d.Prefix.Length == 40 && !d.CaptureComplete && d.Sha256 == Hash(bytes));
            var complete = await Digest(pair.Meta, PostgresNativeEvidenceReader.MaximumMetadataBytes);
            Require(complete.CaptureComplete && complete.Prefix.SequenceEqual(pair.Meta));
        });
        await Check("stream-capture-invalid-limit", async () =>
        {
            try { await Digest([1], PostgresNativeEvidenceReader.MaximumMetadataBytes + 1); throw new InvalidOperationException(); }
            catch (ArgumentOutOfRangeException) { }
        });
        await Check("stream-cancellation", async () =>
        {
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            try { await PostgresNativeEvidenceReader.ReadAsync(new MemoryStream([1]), 40, cancelled.Token); throw new InvalidOperationException(); }
            catch (OperationCanceledException) { }
        });
        foreach (var (magic, major) in new[] { ((ushort)0xD110, 15), ((ushort)0xD116, 17), ((ushort)0xD118, 18) })
            await Check($"wal-layout-{major}", async () => { var o = PostgresNativeEvidenceReader.ReadWal("000000010000000000000001", await Digest(WalBytes(magic), 40)); Require(o.State == "header_observed" && o.PgMajor == major && o.SegmentBytes == 1024 * 1024); });
        foreach (var (name, transform, expected) in new (string, Func<byte[], byte[]>, string)[]
        {
            ("wal-truncated", b => b[..20], "wal_header_truncated"),
            ("wal-short-file", b => b[..4096], "wal_header_invalid"),
            ("wal-unknown-layout", b => { b[0] = 0; b[1] = 0; return b; }, "wal_layout_unsupported"),
            ("wal-invalid-flags", b => { b[2] = 0; return b; }, "wal_header_invalid"),
            ("wal-unknown-flags", b => { b[3] = 128; return b; }, "wal_header_invalid"),
            ("wal-invalid-block-size", b => { b[36] = 1; return b; }, "wal_header_invalid"),
            ("wal-name-timeline-mismatch", b => { b[4] = 2; return b; }, "wal_name_header_mismatch"),
            ("wal-address-mismatch", b => { b[8] = 1; return b; }, "wal_name_header_mismatch")
        })
            await Check(name, async () => { var o = PostgresNativeEvidenceReader.ReadWal("000000010000000000000001", await Digest(transform(WalBytes(0xD110)), 40)); Require(o.ReasonCode == expected && o.SystemIdentifier is null); });
        foreach (var suffix in new[] { ".lz4", ".gz", ".partial", ".history" })
            await Check("wal-unsupported" + suffix, async () => { var o = PostgresNativeEvidenceReader.ReadWal("000000010000000000000001" + suffix, await Digest(WalBytes(0xD110), 40)); Require(o.State == "unsupported" && o.SystemIdentifier is null); });
        await Check("wal-body-not-claimed-as-validated", async () =>
        {
            var bytes = WalBytes(0xD110); var before = await Digest(bytes, 40); bytes[100] ^= 1; var after = await Digest(bytes, 40);
            Require(before.Sha256 != after.Sha256 && PostgresNativeEvidenceReader.ReadWal("000000010000000000000001", after).State == "header_observed");
        });
    }

    private static async Task Continuity()
    {
        const long size = 1024 * 1024;
        static PostgresNativeWalContinuity.WalHeader H(ulong address) => new("1", 15, 1, size, RemotePostgresWalCoverage.FormatLsn(address));
        static PostgresNativeWalContinuity.Assessment A(ulong start, ulong finish, params PostgresNativeWalContinuity.WalHeader[] h) =>
            PostgresNativeWalContinuity.Assess("1", 15, 1, RemotePostgresWalCoverage.FormatLsn(start), RemotePostgresWalCoverage.FormatLsn(finish), h);
        var last = ulong.MaxValue / size * size;
        foreach (var (name, result, state, reason) in new (string, PostgresNativeWalContinuity.Assessment, string, string?)[]
        {
            ("continuity-end-exclusive", A(40, size, H(0)), "headers_contiguous", null),
            ("continuity-two-segments", A(40, size * 2, H(0), H(size)), "headers_contiguous", null),
            ("continuity-gap", A(40, size * 3, H(0), H(size * 2)), "gap", "wal_sequence_gap"),
            ("continuity-duplicate", A(40, size, H(0), H(0)), "invalid", "wal_duplicate_position"),
            ("continuity-missing-prefix", A(40, size * 2, H(size)), "insufficient_evidence", "base_wal_range_uncovered"),
            ("continuity-missing-suffix", A(40, size * 2, H(0)), "insufficient_evidence", "base_wal_range_uncovered"),
            ("continuity-no-wal", A(40, size), "insufficient_evidence", "wal_headers_missing"),
            ("continuity-null-header", A(40, size, new PostgresNativeWalContinuity.WalHeader[] { null! }), "invalid", "wal_header_missing"),
            ("continuity-empty-base-range", A(40, 40, H(0)), "insufficient_evidence", "base_identity_incomplete"),
            ("continuity-system-mismatch", A(40, size, H(0) with { SystemIdentifier = "2" }), "invalid", "wal_identity_mismatch"),
            ("continuity-timeline-mismatch", A(40, size, H(0) with { Timeline = 2 }), "invalid", "wal_identity_mismatch"),
            ("continuity-major-mismatch", A(40, size, H(0) with { PgMajor = 17 }), "invalid", "wal_identity_mismatch"),
            ("continuity-segment-size-mismatch", A(40, size, H(0), H(size * 2) with { SegmentBytes = size * 2 }), "invalid", "wal_segment_size_mismatch"),
            ("continuity-invalid-segment-size", A(40, size, H(0) with { SegmentBytes = size * 3 }), "invalid", "wal_identity_mismatch"),
            ("continuity-unaligned-header", A(40, size, H(1)), "invalid", "wal_identity_mismatch"),
            ("continuity-hostile-large-span-bounded", A(40, size, H(0), H(last)), "unsupported", "wal_span_limit"),
            ("continuity-ulong-boundary-no-wrap", A(last + 40, ulong.MaxValue, H(last)), "headers_contiguous", null),
            ("continuity-invalid-lsn", PostgresNativeWalContinuity.Assess("1", 15, 1, "bad", "0/100000", [H(0)]), "insufficient_evidence", "base_identity_incomplete"),
            ("continuity-count-limit", A(40, size, Enumerable.Repeat(H(0), PostgresNativeWalContinuity.MaximumAssessedSegments + 1).ToArray()), "unsupported", "wal_assessment_limit")
        })
            await Check(name, () =>
            {
                Require(result.Status == state && result.ReasonCode == reason && !result.RecoveryProven && !result.TemporalRecoveryProven);
                if (state != "headers_contiguous") Require(result.ObservedThroughLsn is null);
                if (name == "continuity-end-exclusive") Require(result.ObservedThroughLsn == "0/FFFFF");
                if (name == "continuity-ulong-boundary-no-wrap") Require(result.ObservedThroughLsn == "FFFFFFFF/FFFFFFFE");
                if (name == "continuity-gap") Require(result.MissingSegments == 1);
                return Task.CompletedTask;
            });
    }

    private static (byte[] Meta, byte[] Stop) BaseJson()
    {
        const ulong start = ulong.MaxValue - 1023, finish = ulong.MaxValue - 7;
        return (JsonSerializer.SerializeToUtf8Bytes(new { system_identifier = ulong.MaxValue, start_lsn = start, finish_lsn = finish, pg_version = 150000 }),
            JsonSerializer.SerializeToUtf8Bytes(new { SystemIdentifier = ulong.MaxValue, LSN = start, FinishLSN = finish, PgVersion = 150000, Version = 2,
                StartWalFileName = "000000010000000000000001", EndWalFileName = "000000010000000000000001" }));
    }
    private static byte[] WalBytes(ushort magic)
    {
        var b = new byte[1024 * 1024]; BinaryPrimitives.WriteUInt16LittleEndian(b, magic); BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(2), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), 1); BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(8), 1024 * 1024);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(24), ulong.MaxValue); BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(32), 1024 * 1024);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(36), 8192); return b;
    }
    private static Task<PostgresNativeEvidenceReader.Digest> Digest(byte[] b, int capture) => PostgresNativeEvidenceReader.ReadAsync(new MemoryStream(b, false), capture, CancellationToken.None);
    private static byte[] Replace(byte[] b, string from, string to) => Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(b).Replace(from, to, StringComparison.Ordinal));
    private static byte[] AddProperty(byte[] b, string property, string value) { var node = JsonNode.Parse(b)!.AsObject(); node[property] = value; return JsonSerializer.SerializeToUtf8Bytes(node); }
    private static byte[] RemoveProperties(byte[] b, params string[] properties) { var node = JsonNode.Parse(b)!.AsObject(); foreach (var property in properties) node.Remove(property); return JsonSerializer.SerializeToUtf8Bytes(node); }
    private static string Hash(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));
    private static void Require(bool condition) { if (!condition) throw new InvalidOperationException("Validation assertion failed."); }
    private static byte[] ReadPrivate(string path, long maximum = 1024 * 1024)
    {
        var file = new FileInfo(path); var full = Path.GetFullPath(path);
        Require(full.StartsWith(PrivateRoot + "/", StringComparison.Ordinal) && file.Exists && file.LinkTarget is null && file.Length <= maximum);
        Require((File.GetUnixFileMode(full) & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)) == 0);
        return File.ReadAllBytes(full);
    }
    private static async Task Check(string name, Func<Task> action)
    {
        try { await action(); Results.Add(new(name, "PASSOU")); }
        catch (Exception ex) { Results.Add(new(name, "FALHOU", ex.GetType().Name)); }
        Console.WriteLine($"{name}: {Results[^1].Status}");
    }
}
