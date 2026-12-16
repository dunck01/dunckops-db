using DunckOps.Application.Commands.BackupPolicies;
using DunckOps.Application.Commands.Backups;
using DunckOps.Application.Commands.ControlPlane;
using DunckOps.Application.Commands.Restores;
using DunckOps.Application.Commands.SqlClient;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Interfaces.Adapters;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Models;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;
using static DunckOps.Application.Tests.Commands.OperationalTestData;

namespace DunckOps.Application.Tests.Commands;

public class StartBackupCommandHandlerTests
{
    [Fact]
    public async Task Handle_UnsupportedPhysicalBackup_ThrowsBeforeCreatingBackup()
    {
        var database = CreateDatabase();
        var authorization = Substitute.For<IAuthorizationService>();
        authorization.AssertDatabasePermissionAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<Guid>(), "backup", Arg.Any<CancellationToken>()).Returns(database);
        var adapter = Substitute.For<IDatabaseEngineAdapter>();
        adapter.DetectCapabilitiesAsync(database, Arg.Any<CancellationToken>()).Returns(new EngineCapabilities { SupportsLogicalBackup = true });
        var registry = Substitute.For<IEngineAdapterRegistry>();
        registry.GetAdapter(database.Engine).Returns(adapter);
        var context = TestDbFactory.Create();
        var handler = new StartBackupCommandHandler(context, Substitute.For<IBackgroundJobService>(), authorization, registry);

        var act = () => handler.Handle(new StartBackupCommand(Guid.NewGuid(), Guid.NewGuid(), database.Id, "physical"), CancellationToken.None);

        await act.Should().ThrowAsync<NotSupportedException>();
        context.Backups.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_ValidLogicalBackup_PersistsAndEnqueuesJob()
    {
        var database = CreateDatabase();
        var authorization = Substitute.For<IAuthorizationService>();
        authorization.AssertDatabasePermissionAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<Guid>(), "backup", Arg.Any<CancellationToken>()).Returns(database);
        var adapter = Substitute.For<IDatabaseEngineAdapter>();
        adapter.DetectCapabilitiesAsync(database, Arg.Any<CancellationToken>()).Returns(new EngineCapabilities { SupportsLogicalBackup = true });
        var registry = Substitute.For<IEngineAdapterRegistry>();
        registry.GetAdapter(database.Engine).Returns(adapter);
        var jobs = Substitute.For<IBackgroundJobService>();
        var context = TestDbFactory.Create();
        var handler = new StartBackupCommandHandler(context, jobs, authorization, registry);

        var backupId = await handler.Handle(new StartBackupCommand(database.CompanyId, Guid.NewGuid(), database.Id, "logical"), CancellationToken.None);

        context.Backups.Should().ContainSingle(b => b.Id.ToString() == backupId && b.Type == BackupType.Full);
        jobs.Received(1).EnqueueBackupJob(backupId, "logical");
    }
}

public class SqlCommandHandlerTests
{
    [Fact]
    public async Task ExecuteReadOnly_WriteStatement_IsRejectedWithoutExecuting()
    {
        var database = CreateDatabase();
        var authorization = AuthorizedFor(database);
        var orchestrator = Substitute.For<IControlPlaneOrchestrator>();
        var handler = new ExecuteSqlCommandHandler(Substitute.For<IApplicationDbContext>(), authorization, orchestrator, new ConfigurationBuilder().Build(), RegistryFor(database, new EngineCapabilities { SupportsSqlClient = true }));

        var act = () => handler.Handle(new ExecuteSqlCommand(database.CompanyId, Guid.NewGuid(), database.Id, "DELETE FROM users", true), CancellationToken.None);

        await act.Should().ThrowAsync<ForbiddenException>();
        await orchestrator.DidNotReceiveWithAnyArgs().ExecuteSqlAsync(default!, default!, default, default, default);
    }

    [Fact]
    public async Task ExecuteWrite_Viewer_IsRejectedWithoutExecuting()
    {
        var database = CreateDatabase();
        var authorization = AuthorizedFor(database);
        var orchestrator = Substitute.For<IControlPlaneOrchestrator>();
        var handler = new ExecuteSqlCommandHandler(Substitute.For<IApplicationDbContext>(), authorization, orchestrator, new ConfigurationBuilder().Build(), RegistryFor(database, new EngineCapabilities { SupportsSqlClient = true }));

        var act = () => handler.Handle(new ExecuteSqlCommand(database.CompanyId, Guid.NewGuid(), database.Id, "UPDATE users SET name = 'x'", false), CancellationToken.None);

        await act.Should().ThrowAsync<ForbiddenException>();
        await orchestrator.DidNotReceiveWithAnyArgs().ExecuteSqlAsync(default!, default!, default, default, default);
    }

    [Fact]
    public async Task Mutate_UnsupportedOperation_IsRejected()
    {
        var database = CreateDatabase();
        var handler = new MutateTableRowCommandHandler(Substitute.For<IApplicationDbContext>(), AuthorizedFor(database), Substitute.For<IControlPlaneOrchestrator>(), RegistryFor(database, new EngineCapabilities { SupportsSqlClient = true }));

        var act = () => handler.Handle(new MutateTableRowCommand(database.CompanyId, Guid.NewGuid(), database.Id, "truncate", "public", "users", new Dictionary<string, object?>(), new Dictionary<string, object?>()), CancellationToken.None);

        await act.Should().ThrowAsync<DunckOps.Domain.Exceptions.BusinessException>();
    }
}

public class BackupPolicyCommandHandlerTests
{
    [Fact]
    public async Task Create_WhenNotAdmin_IsRejected()
    {
        var authorization = Substitute.For<IAuthorizationService>();
        authorization.HasRoleAtLeastAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), "admin", Arg.Any<CancellationToken>()).Returns(false);
        var handler = new CreateBackupPolicyCommandHandler(TestDbFactory.Create(), authorization, Substitute.For<IControlPlaneOrchestrator>());

        var act = () => handler.Handle(new CreateBackupPolicyCommand(Guid.NewGuid(), Guid.NewGuid(), "0 * * * *", "Days", 7, false, 60, false, null, null), CancellationToken.None);

        await act.Should().ThrowAsync<ForbiddenException>();
    }

    [Fact]
    public async Task Update_EnablingPitr_QueuesInitialFullBackup()
    {
        using var context = TestDbFactory.Create();
        var database = CreateDatabase();
        context.Secrets.Add(new Secret
        {
            Id = database.ConnectionSecretId,
            CompanyId = database.CompanyId,
            Name = "connection",
            EncryptedValue = "encrypted",
            Provider = SecretProvider.Local
        });
        context.DatabaseInstances.Add(database);
        await context.SaveChangesAsync();
        var policy = new BackupPolicy { CompanyId = database.CompanyId, DatabaseInstanceId = database.Id, Schedule = "0 * * * *", RetentionMode = RetentionMode.Days, RetentionValue = 7 };
        context.BackupPolicys.Add(policy);
        await context.SaveChangesAsync();
        context.DatabaseInstances.Should().ContainSingle(d => d.Id == database.Id && d.CompanyId == database.CompanyId);
        (await context.DatabaseInstances.FirstOrDefaultAsync(d => d.Id == database.Id && d.CompanyId == database.CompanyId)).Should().NotBeNull();
        var authorization = Substitute.For<IAuthorizationService>();
        authorization.HasRoleAtLeastAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), "admin", Arg.Any<CancellationToken>()).Returns(true);
        var orchestrator = Substitute.For<IControlPlaneOrchestrator>();
        orchestrator.ApplyBackupPolicySettingsAsync(Arg.Any<DatabaseInstance>(), Arg.Any<BackupPolicy>(), Arg.Any<CancellationToken>()).Returns(new OrchestratorResult(true, null));
        orchestrator.VerifyPitrWalArchiveAsync(Arg.Any<DatabaseInstance>(), Arg.Any<CancellationToken>()).Returns(new OrchestratorResult(true, null));
        var jobs = Substitute.For<IBackgroundJobService>();
        var handler = new UpdateBackupPolicyCommandHandler(context, authorization, orchestrator, jobs);

        var result = await handler.Handle(new UpdateBackupPolicyCommand(
            CompanyId: database.CompanyId,
            UserId: Guid.NewGuid(),
            PolicyId: policy.Id,
            Schedule: "0 * * * *",
            RetentionMode: "Days",
            RetentionValue: 7,
            PitrEnabled: true,
            WalIntervalSeconds: 60,
            AutoHealOnValidationFailure: false,
            ProjectId: null,
            DatabaseInstanceId: database.Id), CancellationToken.None);

        result.Success.Should().BeTrue();
        policy.PitrEnabled.Should().BeTrue();
        policy.DatabaseInstanceId.Should().Be(database.Id);
        await orchestrator.Received(1).ApplyBackupPolicySettingsAsync(Arg.Any<DatabaseInstance>(), Arg.Any<BackupPolicy>(), Arg.Any<CancellationToken>());
        context.Backups.Should().ContainSingle(b => b.DatabaseInstanceId == database.Id && b.Type == BackupType.Full);
        jobs.Received(1).EnqueueBackupJob(Arg.Any<string>(), "full");
    }
}

public class RestoreCommandHandlerTests
{
    [Fact]
    public async Task CreateRestore_WithoutCompletedBackup_RejectsRestore()
    {
        using var context = TestDbFactory.Create();
        var database = CreateDatabase();
        context.DatabaseInstances.Add(database);
        await context.SaveChangesAsync();
        var handler = new CreateRestoreJobCommandHandler(
            context,
            AuthorizedFor(database),
            RegistryFor(database, new EngineCapabilities { SupportsPitr = true }),
            Substitute.For<IBackgroundJobService>(),
            Substitute.For<IEncryptionService>());

        var act = () => handler.Handle(new CreateRestoreJobCommand(database.CompanyId, Guid.NewGuid(), database.Id, "latest", "target", "Host=target", null, null, false, null, null, null, null), CancellationToken.None);

        await act.Should().ThrowAsync<DunckOps.Domain.Exceptions.BusinessException>();
        context.RestoreJobs.Should().BeEmpty();
    }

    [Fact]
    public async Task ValidateRestore_WithoutCompletedBackup_SeedsBackupAndChainsJob()
    {
        using var context = TestDbFactory.Create();
        var database = CreateDatabase();
        context.DatabaseInstances.Add(database);
        await context.SaveChangesAsync();
        var jobs = Substitute.For<IBackgroundJobService>();
        var handler = new ValidateRestoreCommandHandler(
            context,
            AuthorizedFor(database),
            RegistryFor(database, new EngineCapabilities { SupportsPitr = true }),
            jobs);

        var result = await handler.Handle(new ValidateRestoreCommand(database.CompanyId, Guid.NewGuid(), database.Id, "latest"), CancellationToken.None);

        result.RestoreJob.IsValidation.Should().BeTrue();
        context.Backups.Should().ContainSingle(b => b.Type == BackupType.Full && b.Status == JobStatus.Pending);
        jobs.Received(1).EnqueueRestoreAfterBackupJob(Arg.Any<string>(), "full", result.RestoreJob.Id.ToString());
    }
}

public class CreateManagedDatabaseCommandHandlerTests
{
    [Fact]
    public async Task Handle_OrchestratorFailure_DoesNotPersistSecretOrDatabase()
    {
        using var context = TestDbFactory.Create();
        var database = CreateDatabase();
        context.DatabaseInstances.Add(database);
        await context.SaveChangesAsync();
        var authorization = Substitute.For<IAuthorizationService>();
        authorization.HasRoleAtLeastAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), "admin", Arg.Any<CancellationToken>()).Returns(true);
        var orchestrator = Substitute.For<IControlPlaneOrchestrator>();
        orchestrator.CreateManagedDatabaseAsync(database, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new OrchestratorResult(false, "unavailable"));
        var handler = new CreateManagedDatabaseCommandHandler(context, authorization, orchestrator, Substitute.For<IEncryptionService>());

        var act = () => handler.Handle(new CreateManagedDatabaseCommand(database.CompanyId, Guid.NewGuid(), database.Id, "managed", "user", "secret"), CancellationToken.None);

        await act.Should().ThrowAsync<DunckOps.Domain.Exceptions.BusinessException>();
        context.Secrets.Should().BeEmpty();
        context.DatabaseInstances.Should().ContainSingle();
    }
}

internal static class OperationalTestData
{
    public static DatabaseInstance CreateDatabase() => DatabaseInstance.Create(Guid.NewGuid(), Guid.NewGuid(), "primary", DatabaseProvider.External, null, null, Guid.NewGuid());

    public static IAuthorizationService AuthorizedFor(DatabaseInstance database)
    {
        var authorization = Substitute.For<IAuthorizationService>();
        authorization.AssertDatabasePermissionAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), database.Id, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(database);
        return authorization;
    }

    public static IEngineAdapterRegistry RegistryFor(DatabaseInstance database, EngineCapabilities capabilities)
    {
        var adapter = Substitute.For<IDatabaseEngineAdapter>();
        adapter.DetectCapabilitiesAsync(database, Arg.Any<CancellationToken>()).Returns(capabilities);
        var registry = Substitute.For<IEngineAdapterRegistry>();
        registry.GetAdapter(database.Engine).Returns(adapter);
        registry.GetStaticCapabilities(database.Engine).Returns(capabilities);
        return registry;
    }
}
