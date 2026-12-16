using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

public record SeedLocalDemoFixtureCommand(
    Guid CompanyId,
    Guid UserId,
    Guid ProjectId,
    Guid StorageConfigId,
    Guid DatabaseInstanceId) : IRequest<SeedLocalDemoFixtureResult>;

public sealed record SeedLocalDemoFixtureResult(
    Guid ProjectId,
    Guid DatabaseInstanceId,
    bool Created,
    int MetricSnapshots,
    int WalArtifacts);

public sealed class SeedLocalDemoFixtureCommandHandler : IRequestHandler<SeedLocalDemoFixtureCommand, SeedLocalDemoFixtureResult>
{
    private const string TelemetryAnchorBackupName = "demo-fixture-observability-anchor";
    private const string FixtureMarker = "\"demoFixtureOperational\":true";
    private const int MetricsPerDatabase = 48;
    private const int WalArtifactsPerDatabase = 8;

    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;

    public SeedLocalDemoFixtureCommandHandler(IApplicationDbContext context, IAuthorizationService authorizationService)
    {
        _context = context;
        _authorizationService = authorizationService;
    }

    public async Task<SeedLocalDemoFixtureResult> Handle(SeedLocalDemoFixtureCommand request, CancellationToken cancellationToken)
    {
        if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
        {
            throw new ForbiddenException("Apenas administradores podem preparar a fixture demo local.");
        }

        var primaryDatabase = await _context.DatabaseInstances.AsNoTracking().SingleAsync(
            database => database.Id == request.DatabaseInstanceId,
            cancellationToken);
        var managedDatabase = await _context.DatabaseInstances.SingleAsync(
            database => database.Id == request.DatabaseInstanceId,
            cancellationToken);
        managedDatabase.Rename("operacoes-producao");
        managedDatabase.UpdateVersion("17.4");
        managedDatabase.UpdateStatus(HealthStatus.Healthy);

        var portfolioProjects = new[]
        {
            new Project
            {
                CompanyId = request.CompanyId,
                Name = "Plataforma Core",
                Slug = "plataforma-core",
                Description = "Serviços transacionais e dados de clientes.",
                Environment = DunckOps.Domain.Enums.Environment.Production,
                Status = HealthStatus.Healthy
            },
            new Project
            {
                CompanyId = request.CompanyId,
                Name = "Plataforma Staging",
                Slug = "plataforma-staging",
                Description = "Validação de versões antes da publicação.",
                Environment = DunckOps.Domain.Enums.Environment.Staging,
                Status = HealthStatus.Healthy
            },
            new Project
            {
                CompanyId = request.CompanyId,
                Name = "Laboratório de Desenvolvimento",
                Slug = "laboratorio-desenvolvimento",
                Description = "Ambiente de desenvolvimento e testes de integração.",
                Environment = DunckOps.Domain.Enums.Environment.Development,
                Status = HealthStatus.Healthy
            }
        };

        foreach (var project in portfolioProjects)
        {
            if (!await _context.Projects.AsNoTracking().AnyAsync(
                    existing => existing.CompanyId == request.CompanyId && existing.Slug == project.Slug,
                    cancellationToken))
            {
                _context.Projects.Add(project);
            }
        }
        await _context.SaveChangesAsync(cancellationToken);

        var projects = await _context.Projects
            .Where(project => project.CompanyId == request.CompanyId && portfolioProjects.Select(item => item.Slug).Contains(project.Slug))
            .ToDictionaryAsync(project => project.Slug, cancellationToken);
        var portfolioDatabases = new[]
        {
            ("erp-producao", "erp", "plataforma-core", "postgres-prod-01"),
            ("identidade-producao", "identity", "plataforma-core", "postgres-prod-01"),
            ("erp-staging", "erp_staging", "plataforma-staging", "postgres-stg-01"),
            ("catalogo-desenvolvimento", "catalogo_dev", "laboratorio-desenvolvimento", "postgres-dev-01"),
            ("integracoes-desenvolvimento", "integracoes_dev", "laboratorio-desenvolvimento", "postgres-dev-01")
        };

        foreach (var (name, databaseName, projectSlug, host) in portfolioDatabases)
        {
            if (await _context.DatabaseInstances.AsNoTracking().AnyAsync(
                    database => database.CompanyId == request.CompanyId && database.Name == name,
                    cancellationToken))
            {
                continue;
            }

            var database = DatabaseInstance.Create(
                request.CompanyId,
                projects[projectSlug].Id,
                name,
                primaryDatabase.Provider,
                null,
                request.StorageConfigId,
                primaryDatabase.ConnectionSecretId,
                host: host,
                databaseName: databaseName);
            database.UpdateStatus(HealthStatus.Healthy);
            database.UpdateVersion("17.4");
            _context.DatabaseInstances.Add(database);
        }
        await _context.SaveChangesAsync(cancellationToken);

        var databases = await _context.DatabaseInstances
            .Where(database => database.CompanyId == request.CompanyId &&
                (database.Id == request.DatabaseInstanceId || portfolioDatabases.Select(item => item.Item1).Contains(database.Name)))
            .OrderBy(database => database.Name)
            .ToListAsync(cancellationToken);

        var telemetryExists = await _context.Backups.AsNoTracking().AnyAsync(
            backup => backup.CompanyId == request.CompanyId && backup.BackupName == TelemetryAnchorBackupName,
            cancellationToken);
        if (telemetryExists)
        {
            return new SeedLocalDemoFixtureResult(
                request.ProjectId,
                request.DatabaseInstanceId,
                false,
                databases.Count * MetricsPerDatabase,
                databases.Count * WalArtifactsPerDatabase);
        }

        var now = DateTime.UtcNow;
        var policiesByDatabase = await _context.BackupPolicys.AsNoTracking()
            .Where(policy => policy.CompanyId == request.CompanyId && policy.DatabaseInstanceId != null)
            .Select(policy => policy.DatabaseInstanceId!.Value)
            .ToListAsync(cancellationToken);
        var successfulBackups = new List<Backup>();
        var failedBackups = new List<Backup>();
        var restoreJobs = new List<RestoreJob>();

        for (var databaseIndex = 0; databaseIndex < databases.Count; databaseIndex++)
        {
            var database = databases[databaseIndex];
            var isPrimary = database.Id == request.DatabaseInstanceId;
            var isStaging = database.Name == "erp-staging";
            var isPitrGap = database.Name == "integracoes-desenvolvimento";
            var currentBackup = CreateVerifiedBackup(
                request.CompanyId,
                database.Id,
                request.StorageConfigId,
                isPrimary ? TelemetryAnchorBackupName : $"demo-fixture-{database.Name}-full-current",
                now.AddMinutes(-35 - databaseIndex * 3),
                1_650_000_000L + databaseIndex * 430_000_000L,
                118_000 + databaseIndex * 19_000,
                databaseIndex);
            var previousBackup = CreateVerifiedBackup(
                request.CompanyId,
                database.Id,
                request.StorageConfigId,
                $"demo-fixture-{database.Name}-full-previous",
                now.AddHours(-8).AddMinutes(-databaseIndex * 7),
                1_590_000_000L + databaseIndex * 410_000_000L,
                104_000 + databaseIndex * 17_000,
                databaseIndex + 10);
            successfulBackups.AddRange(currentBackup, previousBackup);
            AddBackupArtifacts(request.CompanyId, request.StorageConfigId, currentBackup, databaseIndex);
            AddBackupArtifacts(request.CompanyId, request.StorageConfigId, previousBackup, databaseIndex + 10);

            if (isStaging)
            {
                var failedBackup = new Backup
                {
                    CompanyId = request.CompanyId,
                    DatabaseInstanceId = database.Id,
                    StorageConfigId = request.StorageConfigId,
                    BackupName = "demo-fixture-erp-staging-storage-retry",
                    Type = BackupType.Full,
                    Status = JobStatus.Failed,
                    StartedAt = now.AddHours(-2),
                    CompletedAt = now.AddHours(-2).AddMinutes(3),
                    DurationMs = 180_000,
                    Attempts = 2,
                    ErrorMessage = "Storage timeout ao enviar o manifesto para o bucket local.",
                    Logs = "Tentativa controlada registrada para demonstrar a fila de exceções."
                };
                failedBackups.Add(failedBackup);
            }

            for (var metricIndex = 0; metricIndex < MetricsPerDatabase; metricIndex++)
            {
                var collectedAt = now.AddMinutes(-((MetricsPerDatabase - metricIndex - 1) * 30 + 2));
                var lastArchivedAt = isPitrGap && metricIndex == MetricsPerDatabase - 1
                    ? now.AddMinutes(-95)
                    : isStaging && metricIndex == MetricsPerDatabase - 1
                        ? now.AddMinutes(-14)
                        : collectedAt.AddMinutes(-3);
                _context.MetricSnapshots.Add(new MetricSnapshot
                {
                    CompanyId = request.CompanyId,
                    DatabaseInstanceId = database.Id,
                    Connections = 14 + databaseIndex * 9 + metricIndex % 11,
                    DatabaseSizeBytes = 1_450_000_000L + databaseIndex * 520_000_000L + metricIndex * (6_000_000L + databaseIndex * 500_000L),
                    ArchivedWalCount = 280 + databaseIndex * 46 + metricIndex,
                    ArchivedWalBytes = 3_200_000_000L + databaseIndex * 610_000_000L + metricIndex * 16_777_216L,
                    FailedWalCount = isStaging && metricIndex > 42 ? 1 : 0,
                    LastArchivedAt = lastArchivedAt,
                    CollectedAt = collectedAt,
                    CacheHitRatio = 98.4 + (metricIndex % 8) * 0.16 - databaseIndex * 0.08,
                    Deadlocks = databaseIndex == 0 && metricIndex > 38 ? 1 : 0,
                    LongRunningTxCount = databaseIndex == 0 && metricIndex % 9 == 0 ? 2 : metricIndex % 13 == 0 ? 1 : 0,
                    IdleInTxCount = databaseIndex == 1 && metricIndex % 12 == 0 ? 1 : 0,
                    TempFilesBytes = (8L + databaseIndex * 3 + metricIndex % 6) * 1_048_576L
                });
            }

            for (var walIndex = 0; walIndex < WalArtifactsPerDatabase; walIndex++)
            {
                var observedAt = now.AddMinutes(-(WalArtifactsPerDatabase - walIndex) * 5 - databaseIndex);
                _context.WalArchiveArtifacts.Add(new WalArchiveArtifact
                {
                    CompanyId = request.CompanyId,
                    DatabaseInstanceId = database.Id,
                    StorageConfigId = request.StorageConfigId,
                    ObjectKey = $"demo/{database.Name}/wal_005/0000000100000000{databaseIndex:X2}{walIndex + 10:X2}",
                    Timeline = "00000001",
                    Segment = $"000000010000{databaseIndex:X2}{walIndex + 10:X2}",
                    SizeBytes = 16_777_216,
                    ObjectLastModifiedAt = observedAt,
                    Sha256 = new string((char)('a' + (databaseIndex + walIndex) % 20), 64),
                    ChecksumVerifiedAt = observedAt.AddSeconds(15),
                    LastObservedAt = observedAt.AddSeconds(15)
                });
            }

            for (var walBackupIndex = 0; walBackupIndex < 3; walBackupIndex++)
            {
                var completedAt = now.AddMinutes(-5 - walBackupIndex * 5 - databaseIndex);
                _context.Backups.Add(new Backup
                {
                    CompanyId = request.CompanyId,
                    DatabaseInstanceId = database.Id,
                    StorageConfigId = request.StorageConfigId,
                    BackupName = $"demo-fixture-{database.Name}-wal-{walBackupIndex + 1:D2}",
                    Type = BackupType.Wal,
                    WalFileName = $"0000000100000000{databaseIndex:X2}{walBackupIndex + 10:X2}",
                    StoragePath = $"demo/{database.Name}/wal_005",
                    SizeBytes = 16_777_216,
                    Status = JobStatus.Completed,
                    StartedAt = completedAt.AddSeconds(-12),
                    CompletedAt = completedAt,
                    DurationMs = 12_000,
                    IsVerified = true,
                    VerifiedAt = completedAt.AddSeconds(8),
                    Logs = "WAL arquivado e checksum confirmado."
                });
            }

            if (!policiesByDatabase.Contains(database.Id))
            {
                _context.BackupPolicys.Add(new BackupPolicy
                {
                    CompanyId = request.CompanyId,
                    ProjectId = database.ProjectId,
                    DatabaseInstanceId = database.Id,
                    Schedule = databaseIndex < 2 ? "0 */6 * * *" : "0 2 * * *",
                    RetentionMode = RetentionMode.Days,
                    RetentionValue = databaseIndex < 2 ? 30 : 14,
                    PitrEnabled = true,
                    WalIntervalSeconds = isStaging ? 600 : 300,
                    AutoHealOnValidationFailure = true,
                    LastEnqueuedAt = now.AddMinutes(-20),
                    LastRetentionAt = now.AddHours(-1)
                });
            }

            restoreJobs.Add(new RestoreJob
            {
                CompanyId = request.CompanyId,
                SourceDatabaseId = database.Id,
                SourceBackupId = currentBackup.Id,
                RestorePoint = now.AddMinutes(-45),
                Status = JobStatus.Completed,
                StartedAt = now.AddMinutes(-30 - databaseIndex),
                CompletedAt = now.AddMinutes(-24 - databaseIndex),
                DurationMs = 360_000 + databaseIndex * 24_000,
                IsValidation = true,
                IsClone = true,
                TargetName = $"demo-validation-{database.Name}",
                ValidationResult = "Restore validado com consistência do catálogo PostgreSQL.",
                Logs = "Validação de restore concluída."
            });

            if (isPitrGap)
            {
                _context.PitrGaps.Add(new PitrGap
                {
                    CompanyId = request.CompanyId,
                    DatabaseInstanceId = database.Id,
                    StartAt = now.AddMinutes(-95),
                    EndAt = now.AddMinutes(-35),
                    Reason = "Indisponibilidade simulada do archiver durante manutenção do host."
                });
                restoreJobs.Add(new RestoreJob
                {
                    CompanyId = request.CompanyId,
                    SourceDatabaseId = database.Id,
                    SourceBackupId = currentBackup.Id,
                    RestorePoint = now.AddHours(-2),
                    Status = JobStatus.Failed,
                    StartedAt = now.AddHours(-2),
                    CompletedAt = now.AddHours(-2).AddMinutes(2),
                    DurationMs = 120_000,
                    Attempts = 1,
                    IsClone = true,
                    TargetName = "demo-restore-investigation",
                    ErrorMessage = "WAL timeline indisponível durante a simulação de restore.",
                    Logs = "Falha controlada de restore para a visão operacional."
                });
            }
        }

        _context.Backups.AddRange(successfulBackups);
        _context.Backups.AddRange(failedBackups);
        _context.RestoreJobs.AddRange(restoreJobs);

        for (var hostMetricIndex = 0; hostMetricIndex < 30; hostMetricIndex++)
        {
            var collectedAt = now.AddMinutes(-(30 - hostMetricIndex) * 4);
            var memoryUsed = 5_154_023_424L + hostMetricIndex * 22_020_096L;
            var diskUsed = 58_940_219_392L + hostMetricIndex * 73_400_320L;
            _context.HostMetricSnapshots.Add(new HostMetricSnapshot
            {
                CompanyId = request.CompanyId,
                CpuUsage = 31 + hostMetricIndex % 9 * 2.7 + (hostMetricIndex > 24 ? 8 : 0),
                MemoryTotal = 17_179_869_184,
                MemoryUsed = memoryUsed,
                MemoryFree = 17_179_869_184 - memoryUsed,
                DiskTotal = 214_748_364_800,
                DiskUsed = diskUsed,
                DiskFree = 214_748_364_800 - diskUsed,
                CollectedAt = collectedAt
            });
        }

        var stagingDatabase = databases.Single(database => database.Name == "erp-staging");
        var pitrGapDatabase = databases.Single(database => database.Name == "integracoes-desenvolvimento");
        _context.Alerts.AddRange(
            new Alert
            {
                CompanyId = request.CompanyId,
                Type = AlertType.BackupFailed,
                Severity = AlertSeverity.Critical,
                Message = "Backup do ERP staging falhou ao gravar o manifesto no storage; nova tentativa está pendente.",
                ResourceType = "backup",
                ResourceId = failedBackups.Single().Id
            },
            new Alert
            {
                CompanyId = request.CompanyId,
                Type = AlertType.WalArchiverStalled,
                Severity = AlertSeverity.Warning,
                Message = "ERP staging ultrapassou o RPO de 10 minutos durante a janela de demonstração.",
                ResourceType = "database",
                ResourceId = stagingDatabase.Id
            },
            new Alert
            {
                CompanyId = request.CompanyId,
                Type = AlertType.PitrCompromised,
                Severity = AlertSeverity.Critical,
                Message = "Gap PITR detectado nas integrações de desenvolvimento; validar a cadeia de WAL antes de restaurar.",
                ResourceType = "database",
                ResourceId = pitrGapDatabase.Id
            });
        _context.JobExecutions.AddRange(
            new JobExecution
            {
                CompanyId = request.CompanyId,
                ProjectId = stagingDatabase.ProjectId,
                Type = "backup",
                Status = JobStatus.Running,
                QueueName = "critical",
                RetryCount = 1,
                MaxRetries = 3,
                StartedAt = now.AddMinutes(-3),
                PayloadJson = "{\"demoFixtureOperational\":true,\"operation\":\"retry-backup\"}",
                ResultJson = "{\"status\":\"running\"}"
            },
            new JobExecution
            {
                CompanyId = request.CompanyId,
                ProjectId = pitrGapDatabase.ProjectId,
                Type = "restore",
                Status = JobStatus.DeadLetter,
                QueueName = "critical",
                RetryCount = 3,
                MaxRetries = 3,
                StartedAt = now.AddMinutes(-50),
                FinishedAt = now.AddMinutes(-48),
                ErrorMessage = "Timeout controlado na rotina de verificação da timeline WAL.",
                PayloadJson = "{\"demoFixtureOperational\":true,\"operation\":\"verify-archive\"}",
                ResultJson = "{\"status\":\"dead_letter\"}"
            });
        await _context.SaveChangesAsync(cancellationToken);

        if (!await _context.AuditLogs.AsNoTracking().AnyAsync(
                log => log.CompanyId == request.CompanyId && log.Metadata != null && log.Metadata.Contains(FixtureMarker),
                cancellationToken))
        {
            foreach (var audit in new[]
                     {
                         ("SEED_OBSERVABILITY", "DatabaseInstance", request.DatabaseInstanceId, "Telemetria operacional adicionada para todo o portfólio."),
                         ("COMPLETE_BACKUP", "Backup", successfulBackups.First().Id, "Backup físico e artefatos validados para a linha de base."),
                         ("COMPLETE_RESTORE", "RestoreJob", restoreJobs.First().Id, "Validação de restore concluída com sucesso."),
                         ("DETECT_PITR_GAP", "DatabaseInstance", pitrGapDatabase.Id, "Gap PITR simulado e alerta correlacionado à timeline WAL.")
                     })
            {
                _context.AuditLogs.Add(new AuditLog
                {
                    CompanyId = request.CompanyId,
                    ProjectId = request.ProjectId,
                    UserId = request.UserId,
                    Action = audit.Item1,
                    EntityType = audit.Item2,
                    EntityId = audit.Item3,
                    Metadata = $"{{\"demoFixtureOperational\":true,\"detail\":\"{audit.Item4}\"}}",
                    IpAddress = "127.0.0.1",
                    UserAgent = "DunckOps local observability fixture"
                });
                // Cada evento precisa ser persistido para encadear a assinatura do anterior.
                await _context.SaveChangesAsync(cancellationToken);
            }
        }

        return new SeedLocalDemoFixtureResult(
            request.ProjectId,
            request.DatabaseInstanceId,
            true,
            databases.Count * MetricsPerDatabase,
            databases.Count * WalArtifactsPerDatabase);
    }

    private static Backup CreateVerifiedBackup(
        Guid companyId,
        Guid databaseId,
        Guid storageConfigId,
        string backupName,
        DateTime completedAt,
        long sizeBytes,
        int durationMs,
        int hashSeed)
    {
        return new Backup
        {
            CompanyId = companyId,
            DatabaseInstanceId = databaseId,
            StorageConfigId = storageConfigId,
            BackupName = backupName,
            Type = BackupType.Full,
            Status = JobStatus.Completed,
            SizeBytes = sizeBytes,
            StartedAt = completedAt.AddMilliseconds(-durationMs),
            CompletedAt = completedAt,
            DurationMs = durationMs,
            IsVerified = true,
            VerifiedAt = completedAt.AddMinutes(1),
            IntegrityVerifiedAt = completedAt.AddMinutes(1),
            IntegrityCheckedAt = completedAt.AddMinutes(1),
            ManifestSha256 = new string((char)('a' + hashSeed % 20), 64),
            ArtifactCount = 2,
            Logs = "Backup físico concluído, manifesto e artefatos validados."
        };
    }

    private void AddBackupArtifacts(Guid companyId, Guid storageConfigId, Backup backup, int hashSeed)
    {
        _context.BackupArtifacts.AddRange(
            new BackupArtifact
            {
                CompanyId = companyId,
                BackupId = backup.Id,
                StorageConfigId = storageConfigId,
                ObjectKey = $"demo/basebackups/{backup.BackupName}/backup_label",
                SizeBytes = 4_096,
                Sha256 = new string((char)('b' + hashSeed % 20), 64),
                ChecksumVerifiedAt = backup.VerifiedAt!.Value
            },
            new BackupArtifact
            {
                CompanyId = companyId,
                BackupId = backup.Id,
                StorageConfigId = storageConfigId,
                ObjectKey = $"demo/basebackups/{backup.BackupName}/base.tar.lz4",
                SizeBytes = (backup.SizeBytes ?? 0) - 4_096,
                Sha256 = new string((char)('c' + hashSeed % 20), 64),
                ChecksumVerifiedAt = backup.VerifiedAt!.Value
            });
    }
}
