using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Security;
using DunckOps.Application.Factories;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Application.Commands.ControlPlane;

public record PromoteDatabaseBranchCommand(Guid CompanyId, Guid UserId, Guid DatabaseId) : IRequest<PromoteDatabaseBranchResultDto>;

public record PromoteDatabaseBranchResultDto(bool Success, Guid PromotedDatabaseId, Guid? PreviousPrimaryDatabaseId, string? Message);

public class PromoteDatabaseBranchCommandHandler : IRequestHandler<PromoteDatabaseBranchCommand, PromoteDatabaseBranchResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IDockerAgentRunner _dockerAgentRunner;
    private readonly IControlPlaneOrchestrator _orchestrator;
    private readonly IBackgroundJobService _backgroundJobService;

    public PromoteDatabaseBranchCommandHandler(
        IApplicationDbContext context,
        IAuthorizationService authorizationService,
        IDockerAgentRunner dockerAgentRunner,
        IControlPlaneOrchestrator orchestrator,
        IBackgroundJobService backgroundJobService)
    {
        _context = context;
        _authorizationService = authorizationService;
        _dockerAgentRunner = dockerAgentRunner;
        _orchestrator = orchestrator;
        _backgroundJobService = backgroundJobService;
    }

    public async Task<PromoteDatabaseBranchResultDto> Handle(PromoteDatabaseBranchCommand request, CancellationToken cancellationToken)
    {
        var authorizedTarget = await _authorizationService.AssertDatabasePermissionAsync(
            request.CompanyId,
            request.UserId,
            request.DatabaseId,
            PermissionNames.StandbyPromote,
            cancellationToken);
        if (authorizedTarget == null)
        {
            throw new NotFoundException("Banco de dados não encontrado ou sem permissão.", "database.not_found");
        }

        if (!authorizedTarget.IsClone && authorizedTarget.IsDefaultBranch && !authorizedTarget.IsDelayedStandby)
        {
            return new PromoteDatabaseBranchResultDto(true, authorizedTarget.Id, null, DunckOps.Application.Common.Helpers.LocalizedText.Select("Este banco já é o principal.", "This database is already the primary."));
        }

        var currentPrimaryId = await DatabaseBranchPromotionGuard.AssertCurrentPrimaryPermissionAsync(
            _context,
            _authorizationService,
            request.CompanyId,
            request.UserId,
            authorizedTarget,
            cancellationToken);

        var target = await _context.DatabaseInstances
            .Include(d => d.ConnectionSecret)
            .Include(d => d.StorageConfig)
                .ThenInclude(s => s!.AccessKeySecret)
            .Include(d => d.StorageConfig)
                .ThenInclude(s => s!.SecretKeySecret)
            .Include(d => d.BackupEncryptionSecret)
            .FirstAsync(d => d.Id == request.DatabaseId && d.CompanyId == request.CompanyId, cancellationToken);

        var wasDelayedStandby = target.IsDelayedStandby;
        var lineageRootId = target.LineageRootId ?? target.ClonedFromId ?? target.Id;
        var currentPrimary = currentPrimaryId.HasValue
            ? await _context.DatabaseInstances
                .Include(d => d.BackupEncryptionSecret)
                .Include(d => d.StorageConfig)
                    .ThenInclude(s => s!.AccessKeySecret)
                .Include(d => d.StorageConfig)
                    .ThenInclude(s => s!.SecretKeySecret)
                .FirstOrDefaultAsync(d => d.Id == currentPrimaryId.Value && d.CompanyId == request.CompanyId, cancellationToken)
            : null;

        if (target.IsDelayedStandby && target.Provider is DatabaseProvider.Docker or DatabaseProvider.DockerClone)
        {
            var standbyStatus = await _dockerAgentRunner.GetPostgresStandbyStatusAsync(target.Name, cancellationToken);
            if (standbyStatus.InRecovery)
            {
                await _dockerAgentRunner.PromotePostgresStandbyAsync(target.Name, null, false, cancellationToken);
            }
        }

        currentPrimary?.DemoteToBackup();
        target.SetLineageRoot(lineageRootId);
        InheritPrimaryProtection(target, currentPrimary);
        target.PromoteToPrimary(currentPrimary?.Id);

        BackupPolicy? inheritedPolicy = null;
        if (wasDelayedStandby)
        {
            inheritedPolicy = await InheritBackupPolicyAsync(target, currentPrimary, request.CompanyId, cancellationToken);
        }

        await _context.SaveChangesAsync(cancellationToken);

        if (target.Provider is DatabaseProvider.Docker or DatabaseProvider.DockerClone)
        {
            if (wasDelayedStandby && inheritedPolicy != null)
            {
                var prepared = await _context.DatabaseInstances
                    .Include(d => d.ConnectionSecret)
                    .Include(d => d.StorageConfig)
                        .ThenInclude(s => s!.AccessKeySecret)
                    .Include(d => d.StorageConfig)
                        .ThenInclude(s => s!.SecretKeySecret)
                    .Include(d => d.BackupEncryptionSecret)
                    .FirstAsync(d => d.Id == target.Id, cancellationToken);
                await ActivatePromotedPrimaryAsync(prepared, inheritedPolicy, request.UserId, cancellationToken);
            }
            else
            {
                await ApplyProductionProfileAsync(target.Name, cancellationToken);
            }
        }

        var message = wasDelayedStandby
            ? DunckOps.Application.Common.Helpers.LocalizedText.Select("Espelho promovido a principal. Agenda, retenção e WAL da PRD anterior foram copiados; o archive foi religado e o primeiro backup foi enfileirado. O principal anterior permanece como backup protegido.", "Mirror promoted to primary. Scheduling, retention and WAL settings were copied from the previous primary; archiving was re-enabled and the first backup queued. The previous primary remains a protected backup.")
            : DunckOps.Application.Common.Helpers.LocalizedText.Select("Branch promovida para principal. O principal anterior foi preservado como backup protegido.", "Branch promoted to primary. The previous primary was preserved as a protected backup.");

        return new PromoteDatabaseBranchResultDto(true, target.Id, currentPrimary?.Id, message);
    }

    private static void InheritPrimaryProtection(DatabaseInstance target, DatabaseInstance? currentPrimary)
    {
        if (currentPrimary == null)
        {
            return;
        }

        if (!target.StorageConfigId.HasValue && currentPrimary.StorageConfigId.HasValue)
        {
            target.UpdateStorageConfig(currentPrimary.StorageConfigId);
            target.StorageConfig = currentPrimary.StorageConfig;
        }

        if (!target.BackupEncryptionSecretId.HasValue && currentPrimary.BackupEncryptionSecretId.HasValue)
        {
            target.SetBackupEncryptionSecret(currentPrimary.BackupEncryptionSecretId);
            target.BackupEncryptionSecret = currentPrimary.BackupEncryptionSecret;
        }
    }

    private async Task<BackupPolicy> InheritBackupPolicyAsync(
        DatabaseInstance target,
        DatabaseInstance? currentPrimary,
        Guid companyId,
        CancellationToken cancellationToken)
    {
        var existing = await _context.BackupPolicys
            .FirstOrDefaultAsync(p => p.DatabaseInstanceId == target.Id && p.CompanyId == companyId, cancellationToken);
        if (existing != null)
        {
            return existing;
        }

        BackupPolicy? sourcePolicy = null;
        if (currentPrimary != null)
        {
            sourcePolicy = await _context.BackupPolicys
                .AsNoTracking()
                .Where(p => p.DatabaseInstanceId == currentPrimary.Id && p.CompanyId == companyId)
                .OrderByDescending(p => p.UpdatedAt ?? p.CreatedAt)
                .FirstOrDefaultAsync(cancellationToken);
        }

        BackupPolicy policy;
        if (sourcePolicy != null)
        {
            policy = DefaultBackupPolicyFactory.CopyForDatabase(sourcePolicy, target);
        }
        else
        {
            var company = await _context.Companies.FirstOrDefaultAsync(c => c.Id == companyId, cancellationToken)
                ?? throw new BusinessException(LocalizedText.Select("Empresa não encontrada para criar a política de backup do novo principal.", "Company not found while creating the backup policy for the new primary."), "delayed_standby.company_missing");
            policy = DefaultBackupPolicyFactory.CreateForDatabase(company, target);
        }

        _context.BackupPolicys.Add(policy);
        return policy;
    }

    private async Task ActivatePromotedPrimaryAsync(
        DatabaseInstance target,
        BackupPolicy policy,
        Guid userId,
        CancellationToken cancellationToken)
    {
        if (policy.PitrEnabled && target.StorageConfig == null)
        {
            throw new BusinessException(
                LocalizedText.Select("O espelho foi promovido, mas não há storage vinculado para religar o archive WAL. Vincule o storage da PRD anterior antes de criar o próximo espelho.", "The mirror was promoted, but no storage is linked to reconnect WAL archiving. Link the previous production storage before creating the next mirror."),
                "delayed_standby.promote.storage_missing");
        }

        if (policy.PitrEnabled)
        {
            var applyResult = await _orchestrator.ApplyBackupPolicySettingsAsync(target, policy, cancellationToken);
            if (!applyResult.Success)
            {
                throw new BusinessException(
                    LocalizedText.Select($"O espelho foi promovido, mas o archive WAL não pôde ser aplicado: {applyResult.Error}", $"The mirror was promoted, but WAL archiving could not be applied: {applyResult.Error}"),
                    "delayed_standby.promote.archive_failed");
            }
        }

        await ApplyProductionProfileAsync(target.Name, cancellationToken);

        if (policy.PitrEnabled)
        {
            var verification = await _orchestrator.VerifyPitrWalArchiveAsync(target, cancellationToken);
            if (!verification.Success)
            {
                throw new BusinessException(
                    LocalizedText.Select($"O espelho foi promovido, mas o arquivamento WAL ainda não foi confirmado no storage: {verification.Error}", $"The mirror was promoted, but WAL archiving has not been confirmed in storage yet: {verification.Error}"),
                    "delayed_standby.promote.wal_unverified");
            }
        }

        var hasFullBackup = await _context.Backups.AnyAsync(
            b => b.DatabaseInstanceId == target.Id && b.Type == BackupType.Full,
            cancellationToken);
        if (hasFullBackup)
        {
            return;
        }

        var backup = new Backup
        {
            CompanyId = target.CompanyId,
            DatabaseInstanceId = target.Id,
            StorageConfigId = target.StorageConfigId,
            BackupName = $"PromotedPrimaryBaseBackup_{DateTime.UtcNow:yyyyMMddHHmmss}",
            Type = BackupType.Full,
            Status = JobStatus.Pending,
            UserId = userId,
            CorrelationId = Guid.NewGuid(),
            EncryptionSecretId = target.BackupEncryptionSecretId
        };
        _context.Backups.Add(backup);
        await _context.SaveChangesAsync(cancellationToken);
        _backgroundJobService.EnqueueBackupJob(backup.Id.ToString(), "full");
    }

    private async Task ApplyProductionProfileAsync(string containerName, CancellationToken cancellationToken)
    {
        await _dockerAgentRunner.StartContainerAsync(containerName, cancellationToken);

        var command = "printf '%s\\n' \"shared_buffers = '128MB'\" \"max_connections = 100\" \"work_mem = '4MB'\" \"maintenance_work_mem = '64MB'\" \"jit = off\" >> \"$PGDATA/postgresql.auto.conf\"";
        var result = await _dockerAgentRunner.ExecInContainerAsync(containerName, new[] { "/bin/sh", "-lc", command }, cancellationToken: cancellationToken);
        if (result.Code != 0)
        {
            throw new ServiceUnavailableException(LocalizedText.Select($"Falha ao aplicar perfil de produção: {result.StdErr}", $"Failed to apply the production profile: {result.StdErr}"), "database.promote.apply_profile_failed");
        }

        await _dockerAgentRunner.RestartContainerAsync(containerName, cancellationToken);
        await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
    }
}

internal static class DatabaseBranchPromotionGuard
{
    public static async Task<Guid?> AssertCurrentPrimaryPermissionAsync(
        IApplicationDbContext context,
        IAuthorizationService authorizationService,
        Guid companyId,
        Guid userId,
        DatabaseInstance target,
        CancellationToken cancellationToken)
    {
        var lineageRootId = target.LineageRootId ?? target.ClonedFromId ?? target.Id;
        var currentPrimaryId = await context.DatabaseInstances
            .Where(d =>
                d.CompanyId == companyId &&
                (d.Id == lineageRootId || d.LineageRootId == lineageRootId || d.ClonedFromId == lineageRootId) &&
                d.IsDefaultBranch &&
                d.Id != target.Id)
            .OrderByDescending(d => d.UpdatedAt ?? d.CreatedAt)
            .Select(d => (Guid?)d.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (currentPrimaryId.HasValue && await authorizationService.AssertDatabasePermissionAsync(
                companyId,
                userId,
                currentPrimaryId.Value,
                PermissionNames.StandbyPromote,
                cancellationToken) == null)
        {
            throw new ForbiddenException("Forbidden");
        }

        return currentPrimaryId;
    }
}
