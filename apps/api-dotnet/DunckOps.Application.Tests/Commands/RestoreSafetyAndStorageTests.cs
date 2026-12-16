using DunckOps.Application.Commands.ControlPlane;
using DunckOps.Application.Common;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace DunckOps.Application.Tests.Commands;

public sealed class RestoreSafetyAndStorageTests
{
    [Fact]
    public async Task PointInTimeRestore_WithConfirmedGap_IsRejected()
    {
        using var context = TestDbFactory.Create();
        var database = CreateDatabaseWithStorage();
        await AddEligibleBackupAsync(context, database);
        context.PitrGaps.Add(new PitrGap
        {
            CompanyId = database.CompanyId,
            DatabaseInstanceId = database.Id,
            StartAt = DateTime.UtcNow.AddMinutes(-30),
            EndAt = DateTime.UtcNow.AddMinutes(-20),
            Reason = "WAL ausente"
        });
        await context.SaveChangesAsync(CancellationToken.None);

        var act = () => RestorePrerequisiteGuard.EnsureBackupChainReadyOrSeedInitialBackupAsync(
            context,
            database,
            database.CompanyId,
            Guid.NewGuid(),
            DateTime.UtcNow.AddMinutes(-10).ToString("O"),
            false,
            CancellationToken.None);

        var exception = await act.Should().ThrowAsync<BusinessException>();
        exception.Which.Code.Should().Be("restore.pitr_compromised");
    }

    [Fact]
    public async Task PointInTimeRestore_WithOnlyOneConfirmedWal_IsRejected()
    {
        using var context = TestDbFactory.Create();
        var database = CreateDatabaseWithStorage();
        await AddEligibleBackupAsync(context, database);
        context.WalArchiveArtifacts.Add(new WalArchiveArtifact
        {
            CompanyId = database.CompanyId,
            DatabaseInstanceId = database.Id,
            StorageConfigId = database.StorageConfigId!.Value,
            ObjectKey = "wal/000000010000000000000001",
            SizeBytes = 1024,
            Sha256 = "checksum",
            ChecksumVerifiedAt = DateTime.UtcNow,
            ObjectLastModifiedAt = DateTime.UtcNow,
            LastObservedAt = DateTime.UtcNow
        });
        await context.SaveChangesAsync();

        var act = () => RestorePrerequisiteGuard.EnsureBackupChainReadyOrSeedInitialBackupAsync(
            context,
            database,
            database.CompanyId,
            Guid.NewGuid(),
            DateTime.UtcNow.ToString("O"),
            false,
            CancellationToken.None);

        var exception = await act.Should().ThrowAsync<BusinessException>();
        exception.Which.Code.Should().Be("restore.pitr_wal_missing");
    }

    [Fact]
    public async Task PointInTimeRestore_AtLatestWalTimestamp_IsRejectedUntilSafetyMarginElapses()
    {
        using var context = TestDbFactory.Create();
        var database = CreateDatabaseWithStorage();
        await AddEligibleBackupAsync(context, database);
        var latestWalAt = DateTime.UtcNow;
        context.WalArchiveArtifacts.AddRange(
            CreateConfirmedWal(database, "wal/000000010000000000000001", latestWalAt.AddMinutes(-1)),
            CreateConfirmedWal(database, "wal/000000010000000000000002", latestWalAt));
        await context.SaveChangesAsync();

        var act = () => RestorePrerequisiteGuard.EnsureBackupChainReadyOrSeedInitialBackupAsync(
            context,
            database,
            database.CompanyId,
            Guid.NewGuid(),
            latestWalAt.AddSeconds(-10).ToString("O"),
            false,
            CancellationToken.None);

        var exception = await act.Should().ThrowAsync<BusinessException>();
        exception.Which.Code.Should().Be("restore.pitr_window_unavailable");
    }

    [Fact]
    public async Task TestStorageConfig_WhenConfiguredBucketIsAccessible_MarksConfigHealthy()
    {
        using var context = TestDbFactory.Create();
        var companyId = Guid.NewGuid();
        var accessKey = CreateSecret(companyId, "access-key");
        var secretKey = CreateSecret(companyId, "secret-key");
        var config = new StorageConfig
        {
            CompanyId = companyId,
            ProjectId = Guid.NewGuid(),
            Name = "r2",
            Bucket = "backups",
            Endpoint = "https://example.invalid",
            Provider = StorageProvider.S3,
            AccessKeySecretId = accessKey.Id,
            SecretKeySecretId = secretKey.Id
        };
        context.Secrets.AddRange(accessKey, secretKey);
        context.StorageConfigs.Add(config);
        await context.SaveChangesAsync();

        var authorization = Substitute.For<IAuthorizationService>();
        authorization.HasRoleAtLeastAsync(companyId, Arg.Any<Guid>(), "admin", Arg.Any<CancellationToken>()).Returns(true);
        var storage = Substitute.For<IStorageService>();
        storage.ListBucketsAsync(config, Arg.Any<CancellationToken>()).Returns(["backups"]);
        var handler = new TestStorageConfigCommandHandler(context, authorization, storage);

        var result = await handler.Handle(new TestStorageConfigCommand(companyId, Guid.NewGuid(), config.Id), CancellationToken.None);

        result.Status.Should().Be("healthy");
        config.Status.Should().Be(HealthStatus.Healthy);
        config.LastTestedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task TestStorageConfig_WhenConfiguredBucketIsMissing_MarksConfigUnhealthy()
    {
        using var context = TestDbFactory.Create();
        var companyId = Guid.NewGuid();
        var accessKey = CreateSecret(companyId, "access-key");
        var secretKey = CreateSecret(companyId, "secret-key");
        var config = new StorageConfig
        {
            CompanyId = companyId,
            ProjectId = Guid.NewGuid(),
            Name = "r2",
            Bucket = "backups",
            Endpoint = "https://example.invalid",
            Provider = StorageProvider.S3,
            AccessKeySecretId = accessKey.Id,
            SecretKeySecretId = secretKey.Id
        };
        context.Secrets.AddRange(accessKey, secretKey);
        context.StorageConfigs.Add(config);
        await context.SaveChangesAsync();

        var authorization = Substitute.For<IAuthorizationService>();
        authorization.HasRoleAtLeastAsync(companyId, Arg.Any<Guid>(), "admin", Arg.Any<CancellationToken>()).Returns(true);
        var storage = Substitute.For<IStorageService>();
        storage.ListBucketsAsync(config, Arg.Any<CancellationToken>()).Returns(["another-bucket"]);
        var handler = new TestStorageConfigCommandHandler(context, authorization, storage);

        var result = await handler.Handle(new TestStorageConfigCommand(companyId, Guid.NewGuid(), config.Id), CancellationToken.None);

        result.Status.Should().Be("unhealthy");
        result.Message.Should().Contain("backups");
        config.Status.Should().Be(HealthStatus.Unreachable);
    }

    private static DatabaseInstance CreateDatabaseWithStorage()
    {
        return DatabaseInstance.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "primary",
            DatabaseProvider.External,
            null,
            Guid.NewGuid(),
            Guid.NewGuid());
    }

    private static Secret CreateSecret(Guid companyId, string name) => new()
    {
        CompanyId = companyId,
        Name = name,
        EncryptedValue = "encrypted",
        Provider = SecretProvider.Local
    };

    private static WalArchiveArtifact CreateConfirmedWal(DatabaseInstance database, string objectKey, DateTime observedAt) => new()
    {
        CompanyId = database.CompanyId,
        DatabaseInstanceId = database.Id,
        StorageConfigId = database.StorageConfigId!.Value,
        ObjectKey = objectKey,
        SizeBytes = 1024,
        Sha256 = "checksum",
        ChecksumVerifiedAt = observedAt,
        ObjectLastModifiedAt = observedAt,
        LastObservedAt = observedAt
    };

    private static async Task AddEligibleBackupAsync(IApplicationDbContext context, DatabaseInstance database)
    {
        var backup = new Backup
        {
            CompanyId = database.CompanyId,
            DatabaseInstanceId = database.Id,
            StorageConfigId = database.StorageConfigId,
            BackupName = "full",
            Type = BackupType.Full,
            Status = JobStatus.Completed,
            CompletedAt = DateTime.UtcNow.AddHours(-1),
            ManifestSha256 = "manifest",
            ArtifactCount = 1,
            IntegrityVerifiedAt = DateTime.UtcNow,
            IsVerified = true
        };
        context.Backups.Add(backup);
        context.BackupArtifacts.Add(new BackupArtifact
        {
            CompanyId = database.CompanyId,
            BackupId = backup.Id,
            StorageConfigId = database.StorageConfigId!.Value,
            ObjectKey = "base.tar",
            SizeBytes = 1024,
            Sha256 = "checksum",
            ChecksumVerifiedAt = DateTime.UtcNow
        });
        await context.SaveChangesAsync(CancellationToken.None);
    }
}
