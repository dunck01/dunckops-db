using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Interfaces.Adapters;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Application.Commands.Restores;

public class CreateRestoreJobCommandHandler : IRequestHandler<CreateRestoreJobCommand, RestoreJob>
{
    public const string LatestBackupTargetMarker = "__DB_PITR_LATEST_BACKUP__";

    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IEngineAdapterRegistry _engineAdapterRegistry;
    private readonly IBackgroundJobService _backgroundJobService;
    private readonly IEncryptionService _encryptionService;

    public CreateRestoreJobCommandHandler(
        IApplicationDbContext context,
        IAuthorizationService authorizationService,
        IEngineAdapterRegistry engineAdapterRegistry,
        IBackgroundJobService backgroundJobService,
        IEncryptionService encryptionService)
    {
        _context = context;
        _authorizationService = authorizationService;
        _engineAdapterRegistry = engineAdapterRegistry;
        _backgroundJobService = backgroundJobService;
        _encryptionService = encryptionService;
    }

    public async Task<RestoreJob> Handle(CreateRestoreJobCommand request, CancellationToken cancellationToken)
    {
        var database = await _authorizationService.AssertDatabasePermissionAsync(request.CompanyId, request.UserId, request.DatabaseInstanceId, "restore", cancellationToken);

        if (database == null)
        {
            throw new NotFoundException("Database not found or access forbidden");
        }


        if (!request.IsClone)
        {
            throw new BusinessException(
                LocalizedText.Select("Restore externo ainda não está homologado. Use o clone Docker isolado para recuperar o banco sem sobrescrever o destino.", "External restore is not certified yet. Use the isolated Docker clone to recover the database without overwriting the destination."),
                "restore.external_not_supported");
        }

        var capabilities = await _engineAdapterRegistry.GetAdapter(database.Engine).DetectCapabilitiesAsync(database, cancellationToken);
        if (!capabilities.SupportsPitr && !capabilities.SupportsCloneRestore)
        {
            throw new NotSupportedException("Restore operations are not supported for this database engine.");
        }

        DateTime parsedRestorePoint;
        var useCurrentSource = request.IsClone &&
            (string.Equals(request.RestorePoint, "current", StringComparison.OrdinalIgnoreCase) ||
             request.BranchSourceMode?.Equals("current", StringComparison.OrdinalIgnoreCase) == true);
        var useLatestBackup = string.IsNullOrWhiteSpace(request.RestorePoint) || request.RestorePoint.Equals("latest", StringComparison.OrdinalIgnoreCase);
        var useSelectedBackup = string.Equals(request.RestorePoint, "backup", StringComparison.OrdinalIgnoreCase);
        if (useSelectedBackup && useCurrentSource)
            throw new BusinessException(DunckOps.Application.Common.Helpers.LocalizedText.Select(
                "Não combine um backup específico com cópia do banco atual.",
                "Do not combine a specific backup with current-source copying."), "restore.source_backup_mode_invalid");
        if (useLatestBackup || useCurrentSource || useSelectedBackup)
        {
            parsedRestorePoint = DateTime.UtcNow;
        }
        else if (!DateTime.TryParse(request.RestorePoint, out parsedRestorePoint))
        {
            throw new ArgumentException("Invalid restore point date format.");
        }

        var prerequisitePlan = await RestorePrerequisiteGuard.EnsureBackupChainReadyOrSeedInitialBackupAsync(
            _context,
            database,
            request.CompanyId,
            request.UserId,
            useCurrentSource ? "current" : request.RestorePoint,
            seedInitialBackupWhenMissing: false,
            cancellationToken,
            requestedBackupId: request.SourceBackupId);

        if (useSelectedBackup)
        {
            parsedRestorePoint = await _context.Backups.AsNoTracking()
                .Where(b => b.Id == prerequisitePlan.SourceBackupId && b.CompanyId == request.CompanyId && b.DatabaseInstanceId == request.DatabaseInstanceId)
                .Select(b => b.CompletedAt ?? b.CreatedAt).SingleAsync(cancellationToken);
        }

        Secret? targetConnectionSecret = null;
        if (!request.IsClone)
        {
            if (string.IsNullOrWhiteSpace(request.TargetConnectionString))
            {
                throw new ArgumentException(LocalizedText.Select("String de conexão do destino é obrigatória para restore externo.", "The destination connection string is required for external restore."));
            }

            targetConnectionSecret = new Secret
            {
                CompanyId = request.CompanyId,
                Name = $"restore-{request.TargetName}-connection-string",
                EncryptedValue = _encryptionService.Encrypt(request.TargetConnectionString),
                Provider = SecretProvider.Local
            };
            _context.Secrets.Add(targetConnectionSecret);
        }

        Secret? branchCredentialsSecret = null;
        if (request.IsClone && !string.IsNullOrWhiteSpace(request.BranchPassword))
        {
            branchCredentialsSecret = new Secret
            {
                CompanyId = request.CompanyId,
                Name = $"restore-{Guid.NewGuid():N}-branch-credentials",
                Provider = SecretProvider.Local,
                EncryptedValue = _encryptionService.Encrypt(JsonSerializer.Serialize(new
                {
                    password = request.BranchPassword
                }))
            };
            _context.Secrets.Add(branchCredentialsSecret);
        }

        var restoreJob = new RestoreJob
        {
            CompanyId = request.CompanyId,
            SourceDatabaseId = request.DatabaseInstanceId,
            SourceBackupId = prerequisitePlan.SourceBackupId,
            RestorePoint = parsedRestorePoint.ToUniversalTime(),
            Status = JobStatus.Pending,
            IsValidation = false,
            IsClone = request.IsClone,
            TargetName = request.TargetName,
            TargetConnectionSecretId = targetConnectionSecret?.Id,
            // This marker requests recovery to the selected full backup's end,
            // without a time target. SourceBackupId pins the exact WAL-G base.
            TargetDataDirectory = request.IsClone && (useLatestBackup || useSelectedBackup) ? LatestBackupTargetMarker : request.TargetDataDirectory,
            SourceDataDirectory = request.IsClone
                ? JsonSerializer.Serialize(new BranchRestoreOptions(request.BranchDatabaseName, request.BranchUsername, null, useCurrentSource ? "current" : "backup", CredentialSecretId: branchCredentialsSecret?.Id))
                : request.SourceDataDirectory,
            UserId = request.UserId,
            RequestedBy = request.UserId.ToString()
        };

        _context.RestoreJobs.Add(restoreJob);
        await _context.SaveChangesAsync(cancellationToken);

        _backgroundJobService.EnqueueRestoreJob(restoreJob.Id.ToString());

        return restoreJob;
    }
}

public sealed record BranchProtectionStep(string Code, DateTime At, Guid? BackupId = null);

public sealed record BranchRestoreOptions(string? DatabaseName, string? Username, string? Password, string? SourceMode = null, string? BackupPrefix = null, bool KeepStandby = false, int? ApplyDelaySeconds = null, Guid? CredentialSecretId = null, Guid? InitialBackupId = null, List<BranchProtectionStep>? ProtectionSteps = null);
