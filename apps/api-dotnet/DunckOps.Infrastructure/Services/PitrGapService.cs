using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Domain;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using DunckOps.Infrastructure.Storage;

namespace DunckOps.Infrastructure.Services;

public class PitrGapService : IPitrGapService
{
    private const string GapAlertMessagePrefix = "A detecção de Gaps de PITR";
    private readonly IApplicationDbContext _context;
    private readonly IEncryptionService _encryptionService;
    private readonly IAlertNotificationService _alertNotificationService;
    private readonly ILogger<PitrGapService> _logger;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly PostgresNativeEvidenceCollector _nativeEvidence;

    public PitrGapService(
        IApplicationDbContext context,
        IEncryptionService encryptionService,
        IAlertNotificationService alertNotificationService,
        ILogger<PitrGapService> logger,
        IServiceScopeFactory scopeFactory,
        PostgresNativeEvidenceCollector nativeEvidence)
    {
        _context = context;
        _encryptionService = encryptionService;
        _alertNotificationService = alertNotificationService;
        _logger = logger;
        _scopeFactory = scopeFactory;
        _nativeEvidence = nativeEvidence;
    }

    public async Task ScanAndRegisterGapsAsync(Guid databaseInstanceId, CancellationToken cancellationToken)
    {
        DatabaseInstance? database = null;
        try
        {
            _logger.LogInformation("Iniciando varredura de gaps de PITR para a base de dados {DatabaseId}", databaseInstanceId);

            database = await _context.DatabaseInstances
                .AsNoTracking()
                .Include(d => d.StorageConfig)
                    .ThenInclude(s => s!.AccessKeySecret)
                .Include(d => d.StorageConfig)
                    .ThenInclude(s => s!.SecretKeySecret)
                .FirstOrDefaultAsync(d => d.Id == databaseInstanceId, cancellationToken);

            if (database == null)
            {
                _logger.LogError("Base de dados {DatabaseId} não encontrada.", databaseInstanceId);
                return;
            }

            // External / cloud databases have logical dumps only: there is no WAL chain of ours to scan.
            if (database.Engine != DatabaseEngine.Postgresql || database.LogicalBackupOnly)
            {
                return;
            }

            var storage = database.StorageConfig;
            if (storage == null)
            {
                _logger.LogWarning("Configurações de storage incompletas ou ausentes para a base de dados {DatabaseId}. Pulando varredura.", databaseInstanceId);
                await RegisterStorageFailureAsync(_context, _alertNotificationService, database, cancellationToken);
                return;
            }

            IReadOnlyList<StoredWalObject> walFiles;
            if (WalGStoragePaths.IsLocal(storage))
            {
                walFiles = LocalWalFileCatalog.List(storage.Prefix, database.Name);
            }
            else
            {
                if (storage.AccessKeySecret == null ||
                    storage.SecretKeySecret == null ||
                    string.IsNullOrWhiteSpace(storage.Bucket))
                {
                    _logger.LogWarning("Configurações de storage incompletas ou ausentes para a base de dados {DatabaseId}. Pulando varredura.", databaseInstanceId);
                    await RegisterStorageFailureAsync(_context, _alertNotificationService, database, cancellationToken);
                    return;
                }

                using var store = ObjectStoreFactory.Create(storage, _encryptionService);
                var databasePrefix = WalGStoragePaths.RelativePrefix(storage.Prefix, database.Name);
                walFiles = await ListWalFilesAsync(store, databasePrefix, cancellationToken);
            }

            _logger.LogInformation("Encontrados {Count} arquivos WAL no storage para a base {DatabaseId}", walFiles.Count, databaseInstanceId);

            if (walFiles.Count <= 1)
            {
                _logger.LogWarning(
                    "Quantidade insuficiente de WALs no storage para determinar continuidade. Gaps e alertas anteriores serão preservados para a base {DatabaseId}.",
                    database.Id);
                await ResolveRecoveredStorageAlertsAsync(database, cancellationToken);
                await _context.SaveChangesAsync(cancellationToken);
                return;
            }

            await ReconcileWalArtifactsAsync(storage, database, walFiles, cancellationToken);
            await ResolveRecoveredStorageAlertsAsync(database, cancellationToken);

            // 2. Agrupar por timeline e ordenar pelo índice real do segmento WAL.
            var gapsFound = new List<PitrGap>();

            var parsedWals = walFiles
                .Select(file =>
                {
                    if (!WalSegmentSequence.TryParseObjectKey(file.Key, out var timeline, out var segmentIndex, out _))
                    {
                        return null;
                    }

                    return new WalMeta(file.Key, timeline, segmentIndex, file.LastModified, file.Size);
                })
                .Where(meta => meta != null)
                .Select(meta => meta!)
                .GroupBy(w => w.Timeline)
                .ToDictionary(g => g.Key, g => g.OrderBy(w => w.Segment).ToList());

            // 3. Analisar sequências por timeline
            foreach (var timelineGroup in parsedWals)
            {
                var timeline = timelineGroup.Key;
                var wals = timelineGroup.Value;

                for (int i = 1; i < wals.Count; i++)
                {
                    var prev = wals[i - 1];
                    var curr = wals[i];

                    // Verificar pulo sequencial
                    var diff = curr.Segment - prev.Segment;
                    if (diff > 1)
                    {
                        // Existe um gap
                        var missingCount = diff - 1;
                        var startGap = prev.LastModified;
                        var endGap = curr.LastModified;

                        var reason = missingCount == 1
                            ? $"Arquivo WAL de sequência intermediária {WalSegmentSequence.FormatFileName(timeline, prev.Segment + 1)} ausente no storage."
                            : $"{missingCount} arquivos WAL de sequência intermediária ausentes no storage (entre {WalSegmentSequence.FormatFileName(timeline, prev.Segment)} e {WalSegmentSequence.FormatFileName(timeline, curr.Segment)}).";

                        gapsFound.Add(new PitrGap
                        {
                            Id = Guid.NewGuid(),
                            CompanyId = database.CompanyId,
                            DatabaseInstanceId = database.Id,
                            StartAt = startGap,
                            EndAt = endGap,
                            Reason = reason
                        });
                    }
                }
            }

            // 4. Sincronizar os gaps detectados com o banco de dados
            var existingGaps = await _context.PitrGaps
                .Where(g => g.DatabaseInstanceId == database.Id)
                .ToListAsync(cancellationToken);

            _context.PitrGaps.RemoveRange(existingGaps);

            if (gapsFound.Count > 0)
            {
                _context.PitrGaps.AddRange(gapsFound);
                _logger.LogWarning("Detectados {Count} gaps de integridade de WALs para a base {DatabaseId}: {Reasons}",
                    gapsFound.Count, database.Id, string.Join("; ", gapsFound.Select(g => g.Reason)));

                // Criar um alerta do tipo PitrCompromised caso tenhamos gaps físicos sequenciais
                Alert? createdAlert = null;
                var hasSequenceGaps = gapsFound.Any(g => g.Reason.Contains("ausente"));
                if (hasSequenceGaps)
                {
                    var alertMessage = $"{GapAlertMessagePrefix} identificou descontinuidades físicas na cadeia de backups para o banco '{database.Name}'. Restores baseados em tempo podem falhar.";
                    var alertExists = await _context.Alerts.AnyAsync(a =>
                        a.CompanyId == database.CompanyId &&
                        a.Type == AlertType.PitrCompromised &&
                        a.ResourceType == "database" &&
                        a.ResourceId == database.Id &&
                        a.ResolvedAt == null &&
                        a.Message.StartsWith(GapAlertMessagePrefix),
                        cancellationToken);

                    if (!alertExists)
                    {
                        createdAlert = new Alert
                        {
                            CompanyId = database.CompanyId,
                            Type = AlertType.PitrCompromised,
                            Severity = AlertSeverity.Critical,
                            ResourceType = "database",
                            ResourceId = database.Id,
                            Message = alertMessage
                        };

                        _context.Alerts.Add(createdAlert);
                    }
                }

                await _context.SaveChangesAsync(cancellationToken);

                if (createdAlert != null)
                {
                    await _alertNotificationService.DispatchAlertNotificationAsync(createdAlert, cancellationToken);
                }
            }
            else
            {
                _logger.LogInformation("Nenhum gap detectado na cadeia de backups da base {DatabaseId}", database.Id);
                await ResolveRecoveredGapAlertsAsync(database, cancellationToken);
                await _context.SaveChangesAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erro ao processar varredura de gaps de PITR para base de dados {DatabaseId}", databaseInstanceId);
            if (database != null)
            {
                // SaveChanges failure leaves pending writes in the scan context.
                await using var scope = _scopeFactory.CreateAsyncScope();
                var failureContext = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
                var failureNotifications = scope.ServiceProvider.GetRequiredService<IAlertNotificationService>();
                await RegisterStorageFailureAsync(failureContext, failureNotifications, database, cancellationToken);
            }
        }
    }

    private async Task RegisterStorageFailureAsync(
        IApplicationDbContext context,
        IAlertNotificationService notifications,
        DatabaseInstance database,
        CancellationToken cancellationToken)
    {
        const string messagePrefix = "A verificação do storage PITR";
        var exists = await context.Alerts.AnyAsync(alert =>
            alert.CompanyId == database.CompanyId &&
            alert.Type == AlertType.StorageUnhealthy &&
            alert.ResourceType == "database" &&
            alert.ResourceId == database.Id &&
            alert.ResolvedAt == null,
            cancellationToken);
        if (exists) return;

        var alert = new Alert
        {
            CompanyId = database.CompanyId,
            Type = AlertType.StorageUnhealthy,
            Severity = AlertSeverity.Critical,
            ResourceType = "database",
            ResourceId = database.Id,
            Message = $"{messagePrefix} não conseguiu listar ou verificar os WALs da base '{database.Name}'. Verifique bucket, credenciais e conectividade."
        };
        context.Alerts.Add(alert);
        await context.SaveChangesAsync(cancellationToken);
        await notifications.DispatchAlertNotificationAsync(alert, cancellationToken);
    }

    private async Task ResolveRecoveredStorageAlertsAsync(DatabaseInstance database, CancellationToken cancellationToken)
    {
        const string messagePrefix = "A verificação do storage PITR";
        var alerts = await _context.Alerts
            .Where(alert => alert.CompanyId == database.CompanyId &&
                            alert.Type == AlertType.StorageUnhealthy &&
                            alert.ResourceType == "database" &&
                            alert.ResourceId == database.Id &&
                            alert.ResolvedAt == null &&
                            alert.Message.StartsWith(messagePrefix))
            .ToListAsync(cancellationToken);
        foreach (var alert in alerts)
        {
            alert.ResolvedAt = DateTime.UtcNow;
            alert.ResolutionReason = "Uma verificação posterior conseguiu acessar o storage PITR.";
            alert.MarkAsUpdated();
        }
    }

    private async Task ResolveRecoveredGapAlertsAsync(DatabaseInstance database, CancellationToken cancellationToken)
    {
        var alerts = await _context.Alerts
            .Where(a => a.CompanyId == database.CompanyId &&
                        a.Type == AlertType.PitrCompromised &&
                        a.ResourceType == "database" &&
                        a.ResourceId == database.Id &&
                         a.ResolvedAt == null &&
                        a.Message.StartsWith(GapAlertMessagePrefix))
            .ToListAsync(cancellationToken);

        foreach (var alert in alerts)
        {
            alert.ResolvedAt = DateTime.UtcNow;
            alert.ResolutionReason = "A varredura posterior não encontrou gaps físicos na cadeia WAL.";
            alert.MarkAsUpdated();
        }
    }

    private async Task ReconcileWalArtifactsAsync(
        StorageConfig storage,
        DatabaseInstance database,
        IReadOnlyList<StoredWalObject> walFiles,
        CancellationToken cancellationToken)
    {
        var observedKeys = walFiles.Select(file => file.Key).ToHashSet(StringComparer.Ordinal);
        var conflictingArtifact = await _context.WalArchiveArtifacts
            .AsNoTracking()
            .Where(a => a.StorageConfigId == storage.Id &&
                        a.DatabaseInstanceId != database.Id && observedKeys.Contains(a.ObjectKey))
            .Select(a => new { a.ObjectKey, a.DatabaseInstanceId })
            .FirstOrDefaultAsync(cancellationToken);
        if (conflictingArtifact != null)
        {
            throw new InvalidOperationException(
                $"WAL object '{conflictingArtifact.ObjectKey}' is already cataloged for database '{conflictingArtifact.DatabaseInstanceId}', not '{database.Id}'. Check PITR storage namespace isolation.");
        }

        var existingArtifacts = await _context.WalArchiveArtifacts
            .Where(a => a.StorageConfigId == storage.Id && a.DatabaseInstanceId == database.Id)
            .ToDictionaryAsync(a => a.ObjectKey, cancellationToken);
        var now = DateTime.UtcNow;

        var missingArtifacts = existingArtifacts
            .Where(pair => !observedKeys.Contains(pair.Key))
            .Select(pair => pair.Value)
            .ToList();
        if (missingArtifacts.Count > 0)
        {
            _context.WalArchiveArtifacts.RemoveRange(missingArtifacts);
            _logger.LogWarning(
                "Removendo {Count} evidências WAL que não existem mais no storage da base {DatabaseId}.",
                missingArtifacts.Count,
                database.Id);
        }

        using var store = WalGStoragePaths.IsLocal(storage) ? null : ObjectStoreFactory.Create(storage, _encryptionService);
        var nativeHashes = await _nativeEvidence.ObservedWalHashesAsync(database, cancellationToken);
        // Upgrade catch-up must not rehash an unbounded historical archive in one scan.
        // Changed/new objects still follow the existing integrity verification path.
        var nativeBackfillRemaining = 4;
        long nativeBackfillBytes = 64L * 1024 * 1024;

        foreach (var file in walFiles)
        {
            var size = file.Size;
            var lastModified = file.LastModified;
            string? timeline = null;
            string? segment = null;
            if (WalSegmentSequence.TryParseObjectKey(file.Key, out var parsedTimeline, out var parsedSegment, out _))
            {
                timeline = parsedTimeline.ToString("X8", CultureInfo.InvariantCulture);
                // The canonical name, not the stored object name, which may carry a compression suffix.
                segment = WalSegmentSequence.FormatFileName(parsedTimeline, parsedSegment)[8..];
            }

            if (!existingArtifacts.TryGetValue(file.Key, out var artifact))
            {
                artifact = new WalArchiveArtifact
                {
                    CompanyId = database.CompanyId,
                    DatabaseInstanceId = database.Id,
                    StorageConfigId = storage.Id,
                    ObjectKey = file.Key
                };
                _context.WalArchiveArtifacts.Add(artifact);
            }

            var sourceChanged = artifact.ETag != file.ETag || artifact.SizeBytes != size || artifact.ObjectLastModifiedAt != lastModified;
            artifact.ETag = file.ETag;
            artifact.SizeBytes = size;
            artifact.ObjectLastModifiedAt = lastModified;
            artifact.Timeline = timeline;
            artifact.Segment = segment;
            artifact.LastObservedAt = now;

            var requiresIntegrityRead = sourceChanged || string.IsNullOrWhiteSpace(artifact.Sha256);
            var needsNativeObservation = !nativeHashes.TryGetValue(artifact.Id, out var nativeHash) || nativeHash != artifact.Sha256;
            var canBackfill = needsNativeObservation && nativeBackfillRemaining > 0 && size >= 0 && size <= nativeBackfillBytes;
            if (requiresIntegrityRead || canBackfill)
            {
                if (!requiresIntegrityRead) { nativeBackfillRemaining--; nativeBackfillBytes -= size; }
                PostgresNativeEvidenceReader.Digest digest;
                if (!string.IsNullOrWhiteSpace(file.LocalPath))
                {
                    await using var stream = File.OpenRead(file.LocalPath);
                    digest = await PostgresNativeEvidenceReader.ReadAsync(stream, PostgresNativeEvidenceReader.LongHeaderBytes, cancellationToken);
                    artifact.ObjectVersion = null;
                }
                else
                {
                    var opened = await store!.OpenReadAsync(file.Key, null, cancellationToken)
                        ?? throw new InvalidDataException(LocalizedText.Select("O objeto WAL mudou durante a observação.", "The WAL object changed during observation."));
                    await using (var content = opened.Content)
                        digest = await PostgresNativeEvidenceReader.ReadAsync(content, PostgresNativeEvidenceReader.LongHeaderBytes, cancellationToken);
                    if (digest.Size != opened.Length) throw new InvalidDataException(LocalizedText.Select(
                        "O objeto WAL mudou durante a observação.", "The WAL object changed during observation."));
                    artifact.ObjectVersion = opened.VersionId;
                }
                if (digest.Size != size) throw new InvalidDataException(LocalizedText.Select(
                    "O objeto WAL mudou durante a observação.", "The WAL object changed during observation."));
                var previousHash = artifact.Sha256;
                artifact.Sha256 = digest.Sha256;
                artifact.ChecksumVerifiedAt = now;
                if (sourceChanged || previousHash != digest.Sha256)
                {
                    artifact.ReplicaVerifiedAt = null;
                    artifact.ReplicaStorageConfigId = null;
                    artifact.ReplicationError = null;
                }
                await _nativeEvidence.ObserveWalAsync(artifact, digest, cancellationToken);
            }

            artifact.MarkAsUpdated();
        }
    }

    private static async Task<List<StoredWalObject>> ListWalFilesAsync(IObjectStore store, string prefix, CancellationToken cancellationToken)
    {
        var files = new List<StoredWalObject>();
        var databasePrefix = prefix.TrimEnd('/') + "/";
        await foreach (var item in store.ListAsync(databasePrefix, cancellationToken))
        {
            var relativeParts = item.Key[databasePrefix.Length..].Split('/');
            if (relativeParts.Length == 2 &&
                relativeParts[0].StartsWith("wal_", StringComparison.OrdinalIgnoreCase) &&
                WalSegmentSequence.TryParseObjectKey(item.Key, out _, out _, out _))
                files.Add(new StoredWalObject(item.Key, item.LastModifiedUtc ?? DateTime.MinValue, item.Size, null, item.ETag));
        }
        return files;
    }

    private static string NormalizePrefix(string? prefix)
    {
        return prefix?.Trim().Trim('/') ?? string.Empty;
    }

    private static string JoinPrefix(params string[] parts)
    {
        return string.Join('/', parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim('/')));
    }

    private record WalMeta(string Key, uint Timeline, ulong Segment, DateTime LastModified, long Size);
}
