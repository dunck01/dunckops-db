using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Common.Helpers;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Common;

public sealed record RestorePrerequisitePlan(Guid? InitialBackupId, Guid? SourceBackupId)
{
    public bool ShouldRunRestoreAfterInitialBackup => InitialBackupId.HasValue;
}

public static class RestorePrerequisiteGuard
{
    private const string InitialBackupRequiredCode = "restore.initial_backup_required";

    public static async Task<RestorePrerequisitePlan> EnsureBackupChainReadyOrSeedInitialBackupAsync(
        IApplicationDbContext context,
        DatabaseInstance database,
        Guid companyId,
        Guid userId,
        string? restorePoint,
        bool seedInitialBackupWhenMissing,
        CancellationToken cancellationToken,
        Guid? requestedBackupId = null)
    {
        var explicitBackup = string.Equals(restorePoint, "backup", StringComparison.OrdinalIgnoreCase);
        if (explicitBackup != requestedBackupId.HasValue)
            throw new BusinessException(LocalizedText.Select(
                "Selecione um backup para o modo de recuperação por backup específico. Não combine essa seleção com banco atual ou PITR.",
                "Select a backup for specific-backup recovery. Do not combine this selection with current-source copying or PITR."), "restore.source_backup_mode_invalid");

        if (IsCurrentSourceRestore(restorePoint))
        {
            return new RestorePrerequisitePlan(null, null);
        }

        var isPostgres = database.Engine == DatabaseEngine.Postgresql;

        var eligibleBackupQuery = context.Backups
            .AsNoTracking()
            .Where(b =>
                b.CompanyId == companyId &&
                b.DatabaseInstanceId == database.Id &&
                b.StorageConfigId == database.StorageConfigId &&
                b.IsActive &&
                b.Type == BackupType.Full &&
                b.Status == JobStatus.Completed &&
                b.IntegrityError == null &&
                (!isPostgres ||
                 (b.ManifestSha256 != null &&
                  b.ArtifactCount > 0 &&
                  b.Artifacts.Count(a =>
                      a.StorageConfigId == database.StorageConfigId &&
                      a.Sha256 != null &&
                      a.Sha256 != string.Empty) == b.ArtifactCount)));

        if (explicitBackup)
        {
            // Scope by company, source, storage, full status and artifact evidence.
            // Never fall back to latest if the selected generation is unavailable.
            var selected = await eligibleBackupQuery.Where(b => b.Id == requestedBackupId &&
                    b.IsActive && b.StoragePath != null && b.StoragePath != string.Empty)
                .Select(b => (Guid?)b.Id).SingleOrDefaultAsync(cancellationToken);
            if (!selected.HasValue)
                throw new BusinessException(LocalizedText.Select(
                    "O backup selecionado não está disponível ou não possui evidência de integridade para esta origem e storage.",
                    "The selected backup is unavailable or lacks integrity evidence for this source and storage."), "restore.source_backup_unavailable");
            return new RestorePrerequisitePlan(null, selected);
        }

        var sourceBackupId = await eligibleBackupQuery
            .OrderByDescending(b => b.CompletedAt ?? b.CreatedAt)
            .Select(b => (Guid?)b.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (!sourceBackupId.HasValue)
        {
            var completedWithoutEvidence = await context.Backups.AsNoTracking().AnyAsync(b =>
                b.CompanyId == companyId &&
                b.DatabaseInstanceId == database.Id &&
                b.Type == BackupType.Full &&
                b.Status == JobStatus.Completed,
                cancellationToken);
            if (completedWithoutEvidence)
            {
                throw new BusinessException(
                    "Existe backup completo, mas a evidência de integridade (manifesto/SHA-256) ainda não foi registrada. Aguarde a reconciliação ou execute uma verificação sob demanda.",
                    "restore.integrity_evidence_pending");
            }

            if (!seedInitialBackupWhenMissing)
            {
                throw new BusinessException(
                    LocalizedText.Select("Este banco ainda não possui um backup físico completo no storage. Execute um backup completo antes de iniciar o restore.", "This database does not have a full physical backup in storage yet. Run a full backup before starting the restore."),
                    InitialBackupRequiredCode);
            }

            var backup = new Backup
            {
                CompanyId = companyId,
                DatabaseInstanceId = database.Id,
                StorageConfigId = database.StorageConfigId,
                BackupName = $"initial-validation-full-{DateTime.UtcNow:yyyyMMddHHmmss}",
                Type = BackupType.Full,
                Status = JobStatus.Pending,
                UserId = userId,
                CorrelationId = Guid.NewGuid(),
                IsVerified = false,
                EncryptionSecretId = database.BackupEncryptionSecretId
            };

            context.Backups.Add(backup);
            await context.SaveChangesAsync(cancellationToken);

            return new RestorePrerequisitePlan(backup.Id, backup.Id);
        }

        if (!IsPointInTimeRestore(restorePoint))
        {
            return new RestorePrerequisitePlan(null, sourceBackupId);
        }

        if (!DateTime.TryParse(restorePoint, out var parsedRestorePoint))
        {
            throw new BusinessException(
                "Ponto de restauração inválido. Informe uma data/hora válida, 'latest' ou 'current'.",
                "restore.invalid_restore_point");
        }

        var restorePointUtc = parsedRestorePoint.ToUniversalTime();
        sourceBackupId = await eligibleBackupQuery
            .Where(b => (b.CompletedAt ?? b.CreatedAt) <= restorePointUtc)
            .OrderByDescending(b => b.CompletedAt ?? b.CreatedAt)
            .Select(b => (Guid?)b.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (!sourceBackupId.HasValue)
        {
            throw new BusinessException(
                "Não existe backup físico completo anterior ao ponto de restauração solicitado. Escolha um ponto posterior ao primeiro backup completo disponível ou execute um novo backup completo.",
                "restore.full_backup_after_restore_point");
        }

        if (!isPostgres)
        {
            return new RestorePrerequisitePlan(null, sourceBackupId);
        }

        // Keep existing diagnostic rejection codes. These coarse checks may
        // reject a request, but passing them must never authorize recovery.
        var sourceBackupAt = await eligibleBackupQuery.Where(b => b.Id == sourceBackupId.Value)
            .Select(b => b.CompletedAt ?? b.CreatedAt).FirstAsync(cancellationToken);
        if (await context.PitrGaps.AsNoTracking().AnyAsync(g =>
            g.CompanyId == companyId && g.DatabaseInstanceId == database.Id &&
            g.EndAt >= sourceBackupAt && g.StartAt <= restorePointUtc, cancellationToken))
            throw new BusinessException(LocalizedText.Select(
                "A cadeia PostgreSQL possui lacunas confirmadas de WAL. Use um backup íntegro.",
                "The PostgreSQL chain has confirmed WAL gaps. Use an intact backup."), "restore.pitr_compromised");

        // Cheap preliminary rejections with stable diagnostic codes; passing them does not authorize recovery.
        var walSummary = await context.WalArchiveArtifacts.AsNoTracking().Where(a =>
                a.CompanyId == companyId && a.DatabaseInstanceId == database.Id &&
                a.StorageConfigId == database.StorageConfigId && a.SizeBytes > 0 &&
                a.ChecksumVerifiedAt != null && a.Sha256 != null && a.Sha256 != string.Empty)
            .GroupBy(_ => 1)
            .Select(g => new { Count = g.Count(), Latest = g.Max(a => a.ObjectLastModifiedAt) })
            .FirstOrDefaultAsync(cancellationToken);
        if (walSummary is null || walSummary.Count < 2)
            throw new BusinessException(LocalizedText.Select(
                "Não há evidência suficiente de WAL arquivado para solicitar PITR.",
                "There is insufficient archived WAL evidence to request PITR."), "restore.pitr_wal_missing");
        var archivedBound = walSummary.Latest.AddSeconds(-PostgresPitrCoverage.ArchiveLatencyMarginSeconds);
        if (archivedBound < restorePointUtc || archivedBound < sourceBackupAt)
            throw new BusinessException(LocalizedText.Select(
                "O ponto solicitado é posterior ao último WAL arquivado e verificado. Escolha um ponto até o limite exibido ou aguarde o próximo arquivamento.",
                "The requested point is later than the last archived and verified WAL. Choose a point up to the displayed limit or wait for the next archive."),
                "restore.pitr_window_unavailable");

        // Native proof: base LSN/timeline from WAL-G metadata and an unbroken run of checksum-verified
        // segments from the base start segment through the requested point (see PostgresPitrCoverage).
        var (window, _) = await PostgresPitrCoverage.ForBackupAsync(context, companyId, database, sourceBackupId.Value,
            sourceBackupAt, cancellationToken);
        if (window is null)
            throw new BusinessException(LocalizedText.Select(
                "A cobertura de WAL deste backup ainda não foi comprovada (início/fim do backup, timeline e sequência contínua de segmentos). Aguarde a verificação do arquivamento ou use o último backup íntegro.",
                "WAL coverage for this backup has not been proven yet (backup start/finish, timeline and an unbroken segment sequence). Wait for archive verification or use the latest intact backup."),
                "restore.pitr_coverage_unverified");
        if (restorePointUtc > window.LatestRecoverableUtc)
            throw new BusinessException(LocalizedText.Select(
                "O ponto solicitado é posterior ao último WAL arquivado e verificado. Escolha um ponto até o limite exibido ou aguarde o próximo arquivamento.",
                "The requested point is later than the last archived and verified WAL. Choose a point up to the displayed limit or wait for the next archive."),
                "restore.pitr_window_unavailable");
        return new RestorePrerequisitePlan(null, sourceBackupId);
    }

    private static bool IsCurrentSourceRestore(string? restorePoint)
    {
        return string.Equals(restorePoint, "current", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPointInTimeRestore(string? restorePoint)
    {
        return !string.IsNullOrWhiteSpace(restorePoint) &&
               !string.Equals(restorePoint, "latest", StringComparison.OrdinalIgnoreCase) &&
               !string.Equals(restorePoint, "current", StringComparison.OrdinalIgnoreCase);
    }
}
