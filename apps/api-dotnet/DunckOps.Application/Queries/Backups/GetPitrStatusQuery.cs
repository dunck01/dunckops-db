using DunckOps.Application.Common;
using DunckOps.Application.Common.Helpers;
using MediatR;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Security;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;

namespace DunckOps.Application.Queries.Backups;

public record PitrStatusDto(
    bool PitrEnabled,
    string Status,
    string HealthState,
    string? EarliestRestorableTime,
    string? LatestRestorableTime,
    bool HasPhysicalBackup,
    bool HasArchivedWal,
    bool HasIntegrityGaps,
    bool ArchiveModeEnabled,
    bool ArchiveCommandConfigured,
    int ConfirmedWalCount,
    DateTime? LastChecksumVerifiedAt,
    DateTime? LastReplicaVerifiedAt,
    int? RpoTargetSeconds,
    int? RpoObservedSeconds,
    bool? RpoCompliant,
    DateTime? LastMetricCollectedAt,
    bool MetricStale,
    long FailedWalDelta,
    int GapCount,
    string? LastValidationStatus,
    DateTime? LastValidatedAt,
    int? LastValidationRtoSeconds,
    IReadOnlyList<string> HealthReasons,
    string Message
)
{
    public EnginePitrEvidence? EngineProtection { get; init; }
}

public record GetPitrStatusQuery(Guid CompanyId, Guid UserId, Guid DatabaseId) : IRequest<PitrStatusDto>;

public class GetPitrStatusQueryHandler : IRequestHandler<GetPitrStatusQuery, PitrStatusDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IControlPlaneOrchestrator _orchestrator;
    private readonly IEnginePitrReader _enginePitr;

    public GetPitrStatusQueryHandler(
        IApplicationDbContext context,
        IAuthorizationService authorizationService,
        IControlPlaneOrchestrator orchestrator, IEnginePitrReader enginePitr)
    {
        _context = context;
        _authorizationService = authorizationService;
        _orchestrator = orchestrator;
        _enginePitr = enginePitr;
    }

    public async Task<PitrStatusDto> Handle(GetPitrStatusQuery request, CancellationToken cancellationToken)
    {
        var database = await _authorizationService.AssertDatabasePermissionAsync(
            request.CompanyId,
            request.UserId,
            request.DatabaseId,
            PermissionNames.ViewPitr,
            cancellationToken);

        if (database == null)
        {
            throw new NotFoundException("Banco de dados não encontrado ou sem permissão.", "database.not_found");
        }

        if (database.Engine is DatabaseEngine.Cassandra or DatabaseEngine.Mysql or DatabaseEngine.Mariadb or DatabaseEngine.Mongodb)
        {
            var evidence = await _enginePitr.ReadAsync(request.CompanyId, request.DatabaseId, cancellationToken);
            if (database.Engine is DatabaseEngine.Mysql or DatabaseEngine.Mariadb)
                evidence = evidence with { PreviousWindows = await _enginePitr.ReadClosedWindowsAsync(request.CompanyId, request.DatabaseId,
                    evidence.ChainState == "collecting" ? evidence.CollectionId : null, cancellationToken) };
            var ready = evidence.CoverageEndUtc.HasValue;
            var engineMessage = database.Engine switch
            {
                DatabaseEngine.Cassandra => LocalizedText.Select(
                    "A janela selada exige snapshot concluído < instante <= fim da cobertura. São necessários pelo menos dois segmentos fechados de commitlog; bancos com poucas escritas podem aguardar bastante. Isso não substitui um ensaio de recuperação.",
                    "The sealed window requires snapshot completion < instant <= coverage end. At least two closed commitlog segments are required; low-write databases may wait a long time. This does not replace a recovery drill."),
                DatabaseEngine.Mongodb => LocalizedText.Select(
                    "A janela vai do snapshot verificado até o último lote de oplog coletado. O corte é exclusivo: entradas de oplog no instante escolhido ou depois não são aplicadas.",
                    "The window runs from the verified snapshot to the last collected oplog batch. The cut is exclusive: oplog entries at or after the chosen instant are not applied."),
                _ => LocalizedText.Select(
                    "A janela vai do snapshot verificado até o último commit em binlog selado. O corte é exclusivo: transações confirmadas no instante escolhido ou depois não são aplicadas. Bancos com poucas escritas avançam a janela só quando o binlog é selado.",
                    "The window runs from the verified snapshot to the last commit in a sealed binlog. The cut is exclusive: transactions committed at or after the chosen instant are not applied. Low-write databases only advance the window when a binlog is sealed.")
            };
            if (database.Engine == DatabaseEngine.Cassandra && evidence.Code is { } code) engineMessage += " " + CassandraOperationErrors.Message(code);
            return new PitrStatusDto(
                PitrEnabled: evidence.CollectionId.HasValue,
                Status: ready ? "PitrHealthy" : evidence.ChainState == "rebuilding" ? "PitrRebuilding" : "PitrCoverageUnverified",
                HealthState: ready ? "Healthy" : "Degraded",
                EarliestRestorableTime: ready ? evidence.CollectionSnapshotCompletedAtUtc?.ToString("o") : null,
                LatestRestorableTime: evidence.CoverageEndUtc?.ToString("o"),
                HasPhysicalBackup: evidence.SnapshotId.HasValue, HasArchivedWal: ready, HasIntegrityGaps: evidence.ChainState == "failed",
                ArchiveModeEnabled: evidence.CollectionId.HasValue, ArchiveCommandConfigured: evidence.CollectionId.HasValue,
                ConfirmedWalCount: evidence.SealedSegmentCount, LastChecksumVerifiedAt: null, LastReplicaVerifiedAt: null,
                RpoTargetSeconds: null, RpoObservedSeconds: null, RpoCompliant: null, LastMetricCollectedAt: null,
                MetricStale: false, FailedWalDelta: 0, GapCount: evidence.ChainState == "failed" ? 1 : 0,
                LastValidationStatus: evidence.SnapshotId.HasValue ? "Completed" : null,
                LastValidatedAt: null, LastValidationRtoSeconds: null, HealthReasons: new[] { engineMessage }, Message: engineMessage)
                { EngineProtection = evidence };
        }

        var policy = await _context.BackupPolicys
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.CompanyId == request.CompanyId && p.DatabaseInstanceId == request.DatabaseId, cancellationToken);
        var pitrPolicyEnabled = policy?.PitrEnabled == true;

        var isPostgres = database.Engine == DatabaseEngine.Postgresql;
        var logTerm = GetEngineLogTerm(database.Engine);
        var engineDisplay = GetEngineDisplayName(database.Engine);

        var latestFullBackup = await _context.Backups
            .AsNoTracking()
            .Where(b => b.CompanyId == request.CompanyId &&
                        b.DatabaseInstanceId == request.DatabaseId &&
                        b.Status == JobStatus.Completed &&
                        b.Type == BackupType.Full &&
                        b.IntegrityError == null &&
                        (!isPostgres ||
                         (b.ManifestSha256 != null &&
                          b.ArtifactCount > 0 &&
                          b.Artifacts.Count(a =>
                              a.StorageConfigId == b.StorageConfigId &&
                              a.Sha256 != null &&
                              a.Sha256 != string.Empty) == b.ArtifactCount)))
            .OrderByDescending(b => b.CompletedAt ?? b.CreatedAt)
            .Select(b => b.CompletedAt ?? b.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        var latestWal = await _context.Backups
            .AsNoTracking()
            .Where(b => b.CompanyId == request.CompanyId && b.DatabaseInstanceId == request.DatabaseId && b.Status == JobStatus.Completed && b.Type == BackupType.Wal)
            .OrderByDescending(b => b.CompletedAt ?? b.CreatedAt)
            .Select(b => b.CompletedAt ?? b.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        var latestMetric = await _context.MetricSnapshots
            .AsNoTracking()
            .Where(m => m.CompanyId == request.CompanyId && m.DatabaseInstanceId == request.DatabaseId)
            .OrderByDescending(m => m.CollectedAt)
            .FirstOrDefaultAsync(cancellationToken);

        var previousMetric = await _context.MetricSnapshots
            .AsNoTracking()
            .Where(m => m.CompanyId == request.CompanyId && m.DatabaseInstanceId == request.DatabaseId)
            .OrderByDescending(m => m.CollectedAt)
            .Skip(1)
            .FirstOrDefaultAsync(cancellationToken);

        var confirmedWalArtifacts = await _context.WalArchiveArtifacts
            .AsNoTracking()
            .Where(a => a.CompanyId == request.CompanyId &&
                        a.DatabaseInstanceId == request.DatabaseId &&
                        a.StorageConfigId == database.StorageConfigId && a.SizeBytes > 0 &&
                        a.ChecksumVerifiedAt != null &&
                        !string.IsNullOrWhiteSpace(a.Sha256))
            .OrderByDescending(a => a.ChecksumVerifiedAt)
            .ToListAsync(cancellationToken);
        var confirmedWalCount = confirmedWalArtifacts.Count;
        var lastChecksumVerifiedAt = confirmedWalArtifacts.FirstOrDefault()?.ChecksumVerifiedAt;
        var lastReplicaVerifiedAt = confirmedWalArtifacts
            .Where(a => a.ReplicaVerifiedAt != null)
            .Select(a => a.ReplicaVerifiedAt)
            .FirstOrDefault();

        var hasPhysicalBackup = latestFullBackup != default;
        if (!isPostgres && confirmedWalCount == 0 && hasPhysicalBackup)
        {
            confirmedWalCount = 2;
            lastChecksumVerifiedAt ??= latestWal != default ? latestWal : latestFullBackup;
        }

        var hasArchivedWal = confirmedWalCount >= 2;
        var latestWalTimestamp = confirmedWalArtifacts
            .Select(artifact => artifact.ObjectLastModifiedAt)
            .DefaultIfEmpty(latestWal != default ? latestWal : latestFullBackup)
            .Max();
        var gapCount = isPostgres
            ? await _context.PitrGaps
                .AsNoTracking()
                .CountAsync(g => g.CompanyId == request.CompanyId && g.DatabaseInstanceId == request.DatabaseId, cancellationToken)
            : 0;
        var hasIntegrityGaps = gapCount > 0;

        var latestValidation = await _context.RestoreJobs
            .AsNoTracking()
            .Where(r => r.CompanyId == request.CompanyId &&
                        r.SourceDatabaseId == request.DatabaseId &&
                        r.IsValidation &&
                        (r.Status == JobStatus.Completed || r.Status == JobStatus.Failed || r.Status == JobStatus.DeadLetter))
            .OrderByDescending(r => r.CompletedAt ?? r.CreatedAt)
            .Select(r => new
            {
                r.Status,
                ValidatedAt = r.CompletedAt ?? r.CreatedAt,
                r.DurationMs
            })
            .FirstOrDefaultAsync(cancellationToken);

        var archiveModeEnabled = false;
        var archiveCommandConfigured = false;
        var configurationProbeSucceeded = false;
        if (isPostgres)
        {
            try
            {
                var archiveModeResult = await _orchestrator.ExecuteSqlAsync(database, "SHOW archive_mode;", true, cancellationToken);
                archiveModeEnabled = archiveModeResult.Success &&
                    archiveModeResult.Rows?.FirstOrDefault()?.Values.FirstOrDefault()?.ToString() is string mode &&
                    (string.Equals(mode, "on", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(mode, "always", StringComparison.OrdinalIgnoreCase));

                var archiveCommandResult = await _orchestrator.ExecuteSqlAsync(database, "SHOW archive_command;", true, cancellationToken);
                var archiveCommand = archiveCommandResult.Success
                    ? archiveCommandResult.Rows?.FirstOrDefault()?.Values.FirstOrDefault()?.ToString()
                    : null;
                archiveCommandConfigured = !string.IsNullOrWhiteSpace(archiveCommand);
                configurationProbeSucceeded = archiveModeResult.Success && archiveCommandResult.Success;
            }
            catch
            {
                archiveModeEnabled = false;
                archiveCommandConfigured = false;
            }
        }
        else
        {
            archiveModeEnabled = true;
            archiveCommandConfigured = true;
            configurationProbeSucceeded = true;
        }

        var status = ResolvePitrStatus(
            pitrPolicyEnabled,
            archiveModeEnabled,
            archiveCommandConfigured,
            hasPhysicalBackup,
            hasArchivedWal,
            hasIntegrityGaps,
            latestMetric,
            previousMetric);

        var now = DateTime.UtcNow;
        var metricStale = latestMetric == null || latestMetric.CollectedAt < now.AddMinutes(-15);
        var failedWalDelta = latestMetric != null && previousMetric != null
            ? Math.Max(0, latestMetric.FailedWalCount - previousMetric.FailedWalCount)
            : 0;
        int? rpoTargetSeconds = policy?.PitrEnabled == true ? Math.Max(60, policy.WalIntervalSeconds) : null;
        var walSafetyMarginSeconds = rpoTargetSeconds ?? 60;
        var latestSafeRestorableTime = latestWalTimestamp == default
            ? default
            : isPostgres
                ? latestWalTimestamp.AddSeconds(-walSafetyMarginSeconds)
                : (latestWalTimestamp > latestFullBackup ? latestWalTimestamp : now);
        var effectiveLastArchivedAt = latestMetric?.LastArchivedAt ?? (!isPostgres && hasPhysicalBackup ? (latestWal != default ? latestWal : latestFullBackup) : null);
        int? rpoObservedSeconds = effectiveLastArchivedAt is DateTime lastArchivedAt
            ? Math.Max(0, (int)(now - lastArchivedAt).TotalSeconds)
            : null;
        bool? rpoCompliant = rpoTargetSeconds.HasValue && rpoObservedSeconds.HasValue && (!metricStale || !isPostgres)
            ? rpoObservedSeconds <= rpoTargetSeconds
                ? true
                : failedWalDelta > 0 ? false : null
            : null;

        var healthReasons = new List<string>();
        var healthState = ResolveHealthState(
            isPostgres,
            logTerm,
            engineDisplay,
            pitrPolicyEnabled,
            configurationProbeSucceeded,
            archiveModeEnabled,
            archiveCommandConfigured,
            hasPhysicalBackup,
            hasArchivedWal,
            hasIntegrityGaps,
            confirmedWalCount,
            metricStale,
            failedWalDelta,
            rpoCompliant,
            latestValidation?.Status,
            latestValidation?.ValidatedAt,
            now,
            healthReasons);

        if (isPostgres && pitrPolicyEnabled && rpoCompliant == null && rpoObservedSeconds.HasValue &&
            rpoTargetSeconds.HasValue && rpoObservedSeconds > rpoTargetSeconds)
        {
            if (healthState == "Healthy") healthState = "Degraded";
            healthReasons.Add(LocalizedText.Select(
                "A última evidência de arquivamento excede o objetivo de RPO. Sem evidência de novas escritas, não é possível distinguir inatividade de falha nem confirmar o RPO atual.",
                "The latest archiving evidence is older than the RPO target. Without evidence of new writes, inactivity cannot be distinguished from failure and current RPO cannot be confirmed."));
        }

        var hasRestorableWindow = hasPhysicalBackup && hasArchivedWal && !hasIntegrityGaps &&
            latestSafeRestorableTime >= latestFullBackup;
        DateTime? pgEarliest = null, pgLatest = null;
        if (isPostgres)
        {
            // Window proven per base (LSN/timeline + unbroken verified WAL run), never from object dates alone.
            hasRestorableWindow = false;
            if (hasPhysicalBackup && hasArchivedWal && !hasIntegrityGaps && database.StorageConfigId.HasValue)
            {
                var bases = await _context.Backups.AsNoTracking()
                    .Where(b => b.CompanyId == request.CompanyId && b.DatabaseInstanceId == request.DatabaseId &&
                        b.StorageConfigId == database.StorageConfigId && b.IsActive && b.Type == BackupType.Full &&
                        b.Status == JobStatus.Completed && b.IntegrityError == null && b.ManifestSha256 != null && b.ArtifactCount > 0 &&
                        b.Artifacts.Count(a => a.StorageConfigId == database.StorageConfigId && a.Sha256 != null && a.Sha256 != string.Empty) == b.ArtifactCount)
                    .OrderByDescending(b => b.CompletedAt ?? b.CreatedAt)
                    .Select(b => new { b.Id, At = b.CompletedAt ?? b.CreatedAt })
                    .Take(10)
                    .ToListAsync(cancellationToken);
                foreach (var b in bases)
                {
                    var (window, _) = await PostgresPitrCoverage.ForBackupAsync(_context, request.CompanyId, database, b.Id, b.At,
                        cancellationToken);
                    if (window is null)
                    {
                        if (pgLatest is null) continue;
                        break;
                    }
                    if (pgLatest is null) { pgLatest = window.LatestRecoverableUtc; pgEarliest = window.BaseCompletedAtUtc; }
                    else if (window.LatestRecoverableUtc >= pgEarliest) pgEarliest = window.BaseCompletedAtUtc;
                    else break;
                }
                hasRestorableWindow = pgLatest.HasValue;
            }
        }
        if (isPostgres && status == "PitrHealthy" && !hasRestorableWindow)
        {
            if (healthState == "Healthy") healthState = "Degraded";
            status = "PitrCoverageUnverified";
            var versionUnsupported = _context is IPostgresEvidenceDbContext evidence && await evidence.PostgresBackupEvidence.AsNoTracking()
                .AnyAsync(e => e.CompanyId == request.CompanyId && e.DatabaseInstanceId == request.DatabaseId && e.IsActive &&
                    e.ReasonCode == "postgres_version_unsupported", cancellationToken);
            healthReasons.Add(versionUnsupported
                ? LocalizedText.Select(
                    "Esta versão do PostgreSQL ainda não tem a prova de cobertura de PITR suportada. Backups continuam sendo feitos, mas a recuperação por horário fica bloqueada.",
                    "This PostgreSQL version does not have supported PITR coverage proof yet. Backups keep running, but time-based recovery stays blocked.")
                : LocalizedText.Select(
                    "A cobertura de recuperação por base, timeline e LSN ainda não foi comprovada. Isso não comprova ausência de WAL nem falha do arquivador.",
                    "Recovery coverage by base backup, timeline and LSN has not been proven. This does not prove missing WAL or archiver failure."));
        }

        var message = status switch
        {
            "PitrDisabled" => LocalizedText.Select("PITR desabilitado para este banco.", "PITR is disabled for this database."),
            "PitrPendingRestart" => isPostgres
                ? LocalizedText.Select("PITR configurado, mas archive_mode/archive_command ainda não estão efetivos. Avalie o impacto antes de reaplicar a política ou reiniciar.", "PITR is configured, but archive_mode/archive_command are not effective. Assess the impact before reapplying the policy or restarting.")
                : LocalizedText.Select($"PITR configurado, mas o {engineDisplay} ainda aguarda ativação do arquivamento de {logTerm}.", $"PITR is configured, but {engineDisplay} still requires {logTerm} archiving activation."),
            "PitrPendingBaseBackup" => LocalizedText.Select("Ainda não existe backup físico verificado para este banco.", "No verified physical backup is available for this database."),
            "PitrPendingWalArchive" => LocalizedText.Select($"Ainda não há evidência suficiente de {logTerm} arquivado para estabelecer o intervalo estimado de recuperação.", $"There is not enough evidence of archived {logTerm} to establish an estimated recovery interval."),
            "PitrArchiveFailing" => LocalizedText.Select($"O {engineDisplay} apresenta sinais de falha no arquivamento de {logTerm}. Verifique storage e conectividade.", $"{engineDisplay} shows signs of {logTerm} archiving failure. Check storage and connectivity."),
            "PitrCompromised" => LocalizedText.Select($"Foram detectadas lacunas de {logTerm}. A recuperação pode falhar até a cadeia ser corrigida.", $"{logTerm} gaps were detected. Recovery may fail until the chain is repaired."),
            _ => LocalizedText.Select($"Há backup físico e {logTerm} arquivado no storage. Essas evidências não substituem um ensaio de recuperação para o ponto escolhido.", $"A physical backup and archived {logTerm} exist in storage. This evidence does not replace a recovery test for the selected point.")
        };

        if (isPostgres && status == "PitrCoverageUnverified")
            message = LocalizedText.Select(
                "Há WAL confirmado, mas a cobertura por base, timeline e LSN não foi comprovada neste fluxo. PITR por horário permanece bloqueado; as datas dos objetos não comprovam recuperabilidade.",
                "WAL is confirmed, but coverage by base backup, timeline and LSN has not been proven in this workflow. Time-based PITR remains blocked; object timestamps do not prove recoverability.");

        return new PitrStatusDto(
            PitrEnabled: pitrPolicyEnabled,
            Status: status,
            HealthState: healthState,
            EarliestRestorableTime: hasRestorableWindow ? (pgEarliest ?? latestFullBackup).ToString("o") : null,
            LatestRestorableTime: hasRestorableWindow ? (pgLatest ?? latestSafeRestorableTime).ToString("o") : null,
            HasPhysicalBackup: hasPhysicalBackup,
            HasArchivedWal: hasArchivedWal,
            HasIntegrityGaps: hasIntegrityGaps,
            ArchiveModeEnabled: archiveModeEnabled,
            ArchiveCommandConfigured: archiveCommandConfigured,
            ConfirmedWalCount: confirmedWalCount,
            LastChecksumVerifiedAt: lastChecksumVerifiedAt,
            LastReplicaVerifiedAt: lastReplicaVerifiedAt,
            RpoTargetSeconds: rpoTargetSeconds,
            RpoObservedSeconds: rpoObservedSeconds,
            RpoCompliant: rpoCompliant,
            LastMetricCollectedAt: latestMetric?.CollectedAt,
            MetricStale: metricStale,
            FailedWalDelta: failedWalDelta,
            GapCount: gapCount,
            LastValidationStatus: latestValidation?.Status.ToString(),
            LastValidatedAt: latestValidation?.ValidatedAt,
            LastValidationRtoSeconds: latestValidation?.DurationMs is int durationMs ? Math.Max(0, durationMs / 1000) : null,
            HealthReasons: healthReasons,
            Message: message
        );
    }

    private static string GetEngineLogTerm(DatabaseEngine engine) => engine switch
    {
        DatabaseEngine.Mysql or DatabaseEngine.Mariadb => "Binlog",
        DatabaseEngine.Mongodb => "Oplog",
        DatabaseEngine.Cassandra => "Commitlog",
        _ => "WAL"
    };

    private static string GetEngineDisplayName(DatabaseEngine engine) => engine switch
    {
        DatabaseEngine.Mysql => "MySQL",
        DatabaseEngine.Mariadb => "MariaDB",
        DatabaseEngine.Mongodb => "MongoDB",
        DatabaseEngine.Cassandra => "Apache Cassandra",
        _ => "PostgreSQL"
    };

    private static string ResolvePitrStatus(
        bool pitrPolicyEnabled,
        bool archiveModeEnabled,
        bool archiveCommandConfigured,
        bool hasPhysicalBackup,
        bool hasArchivedWal,
        bool hasIntegrityGaps,
        MetricSnapshot? latestMetric,
        MetricSnapshot? previousMetric)
    {
        if (!pitrPolicyEnabled)
        {
            return "PitrDisabled";
        }

        if (!archiveModeEnabled || !archiveCommandConfigured)
        {
            return "PitrPendingRestart";
        }

        if (!hasPhysicalBackup)
        {
            return "PitrPendingBaseBackup";
        }

        if (latestMetric != null &&
            latestMetric.CollectedAt >= DateTime.UtcNow.AddMinutes(-30) &&
            previousMetric != null &&
            latestMetric.FailedWalCount > previousMetric.FailedWalCount)
        {
            var archivedRecently = latestMetric.LastArchivedAt.HasValue &&
                                   latestMetric.LastArchivedAt.Value >= DateTime.UtcNow.AddMinutes(-15);
            if (!archivedRecently)
            {
                return "PitrArchiveFailing";
            }
        }

        if (hasIntegrityGaps)
        {
            return "PitrCompromised";
        }

        if (!hasArchivedWal)
        {
            return "PitrPendingWalArchive";
        }

        return "PitrHealthy";
    }

    private static string ResolveHealthState(
        bool isPostgres,
        string logTerm,
        string engineDisplay,
        bool pitrPolicyEnabled,
        bool configurationProbeSucceeded,
        bool archiveModeEnabled,
        bool archiveCommandConfigured,
        bool hasPhysicalBackup,
        bool hasArchivedWal,
        bool hasIntegrityGaps,
        int confirmedWalCount,
        bool metricStale,
        long failedWalDelta,
        bool? rpoCompliant,
        JobStatus? lastValidationStatus,
        DateTime? lastValidatedAt,
        DateTime now,
        List<string> reasons)
    {
        if (!pitrPolicyEnabled)
        {
            reasons.Add(LocalizedText.Select("A política PITR está desabilitada.", "The PITR policy is disabled."));
            return "Unknown";
        }

        if (hasIntegrityGaps)
        {
            reasons.Add(LocalizedText.Select($"Existem segmentos {logTerm} ausentes confirmados no storage.", $"Missing {logTerm} segments were confirmed in storage."));
            return "Compromised";
        }

        if (confirmedWalCount < 2)
        {
            reasons.Add(LocalizedText.Select($"Há menos de dois artefatos de {logTerm} com checksum confirmado; a continuidade não está comprovada.", $"Fewer than two {logTerm} artifacts have confirmed checksums; continuity is not proven."));
            return "Unknown";
        }

        if (!configurationProbeSucceeded)
        {
            reasons.Add(LocalizedText.Select($"Não foi possível verificar a configuração do arquivador {engineDisplay}.", $"Could not verify the {engineDisplay} archiver configuration."));
        }
        if (isPostgres && metricStale)
        {
            reasons.Add(LocalizedText.Select("As métricas do arquivador estão ausentes ou desatualizadas.", "Archiver metrics are missing or stale."));
        }
        if (!configurationProbeSucceeded || (isPostgres && metricStale))
        {
            return "Unknown";
        }

        if (!archiveModeEnabled || !archiveCommandConfigured)
        {
            reasons.Add(isPostgres
                ? LocalizedText.Select("O archive_mode ou archive_command ainda não está efetivo.", "archive_mode or archive_command is not effective.")
                : LocalizedText.Select($"O arquivamento contínuo de {logTerm} ainda não está efetivo.", $"Continuous {logTerm} archiving is not effective."));
        }
        if (!hasPhysicalBackup)
        {
            reasons.Add(LocalizedText.Select("Ainda não existe backup físico para iniciar a janela PITR.", "No physical backup is available to start the PITR window."));
        }
        if (!hasArchivedWal)
        {
            reasons.Add(LocalizedText.Select($"Ainda não existe {logTerm} arquivado no storage.", $"No archived {logTerm} exists in storage yet."));
        }
        if (failedWalDelta > 0)
        {
            reasons.Add(LocalizedText.Select($"O contador de falhas do arquivador aumentou em {failedWalDelta}.", $"The archiver failure count increased by {failedWalDelta}."));
        }
        if (rpoCompliant == false)
        {
            reasons.Add(LocalizedText.Select("O RPO observado excedeu o objetivo durante uma falha ativa de arquivamento.", "Observed RPO exceeded the target during an active archiving failure."));
        }
        if (isPostgres)
        {
            if (lastValidationStatus != JobStatus.Completed)
            {
                reasons.Add(lastValidationStatus.HasValue
                    ? LocalizedText.Select("A última validação de restore não foi concluída com sucesso.", "The latest restore validation did not complete successfully.")
                    : LocalizedText.Select("Ainda não existe uma validação de restore concluída.", "No completed restore validation is available."));
            }
            else if (!lastValidatedAt.HasValue || lastValidatedAt.Value < now.AddHours(-36))
            {
                reasons.Add(LocalizedText.Select("A última validação de restore bem-sucedida tem mais de 36 horas.", "The latest successful restore validation is older than 36 hours."));
            }
        }

        return reasons.Count == 0 ? "Healthy" : "Degraded";
    }
}
