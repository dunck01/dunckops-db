using DunckOps.Application.Common.Helpers;
using DunckOps.Domain.Exceptions;
using System.IO.Pipelines;
using System.Net;
using System.Text.Json;
using DunckOps.Application.Commands.EngineJobs;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DunckOps.Infrastructure.Services;

public sealed class EngineCatalogService(IEngineDbContext context, IEngineArtifactTransport transport,
    IEngineArtifactStore store, IAuthorizationService authorization,
    IServiceProvider services, ICompanyQuotaLock quotaLock, IAlertNotificationService notifications,
    Microsoft.Extensions.Configuration.IConfiguration configuration) : IEngineCatalogService
{
    private DbContext Database => (DbContext)context;

    private async Task<ServerAgentExecutionTarget?> ResolveSourceTargetAsync(EngineSource source, CancellationToken ct)
    {
        var host = await context.EngineHosts.AsNoTracking()
            .SingleOrDefaultAsync(h => h.CompanyId == source.CompanyId && h.Id == source.HostId, ct);
        if (host is null) return null;
        if (host.ServerAgentBindingId is { } bindingId)
        {
            if (host.ServerId is not { } serverId || serverId == Guid.Empty)
                throw new ForbiddenException("Host vinculado sem servidor valido.", "engine_source.host_binding_conflict");
            var binding = await context.ServerAgentBindings.AsNoTracking()
                .SingleOrDefaultAsync(b => b.CompanyId == host.CompanyId && b.Id == bindingId && b.ServerId == serverId &&
                    b.IsActive && b.State == "active", ct)
                ?? throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Vínculo do agente remoto inativo ou pendente de reconciliação.", "Remote agent binding inactive or pending reconciliation."), "server_agent.binding_not_active");
            return new ServerAgentExecutionTarget(host.CompanyId, serverId, binding.Id, binding.AgentInstanceId, binding.Revision);
        }
        return null;
    }

    private static ServerAgentExecutionTarget? ResolveExecutionTarget(EngineOperationExecution execution)
        => execution.ServerId is { } serverId && execution.ServerAgentBindingId is { } bindingId && execution.AgentInstanceId is { } agentInstanceId && execution.BindingRevision is >= 1
            ? new ServerAgentExecutionTarget(execution.CompanyId, serverId, bindingId, agentInstanceId, execution.BindingRevision)
            : null;

    private async Task<ServerAgentExecutionTarget?> ResolvePersistedTargetAsync(EngineOperationExecution execution, EngineSource source, CancellationToken ct)
    {
        var target = ResolveExecutionTarget(execution);
        if (target is not null) return target;
        if (execution.ServerId != null || execution.ServerAgentBindingId != null || execution.AgentInstanceId != null || execution.BindingRevision != null)
            throw new InvalidOperationException("engine_catalog.execution_binding_incomplete");

        var host = await context.EngineHosts.AsNoTracking()
            .SingleOrDefaultAsync(h => h.CompanyId == source.CompanyId && h.Id == source.HostId, ct)
            ?? throw new InvalidOperationException("engine_catalog.source_host_missing");
        if (host.ServerAgentBindingId != null || host.ServerId is { } serverId &&
            await context.ServerAgentBindings.AsNoTracking().AnyAsync(b => b.CompanyId == source.CompanyId &&
                b.ServerId == serverId && b.IsActive, ct))
            throw new InvalidOperationException("engine_catalog.legacy_binding_reconciliation_required");
        return null;
    }

    public async Task<Guid> ImportAsync(Guid companyId, Guid userId, Guid sourceId, Guid nativeId, CancellationToken ct)
    {
        await AuthorizeAsync(companyId, userId, ct);
        var source = await context.EngineSources.AsNoTracking().SingleOrDefaultAsync(x => x.Id == sourceId && x.CompanyId == companyId, ct)
            ?? throw new ForbiddenException();
        var target = await ResolveSourceTargetAsync(source, ct);
        var metadata = await transport.InspectAsync(Selector(source, nativeId, null, target), ct);
        ValidateMetadata(source, nativeId, metadata, null);
        await using var tx = await Database.Database.BeginTransactionAsync(ct);
        await LockAsync(companyId, ct);
        var existing = await context.EngineSnapshots.AsNoTracking().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.Engine == source.Engine && x.SnapshotId == nativeId, ct);
        if (existing != null)
        {
            if (existing.SourceId != source.Id || existing.ManifestSha256 != metadata.ManifestSha256 || existing.State is "deleted" or "deleting")
                throw new InvalidOperationException("engine_catalog.import_identity_conflict");
            return existing.Id;
        }
        var snapshot = Snapshot(source, nativeId, metadata);
        snapshot.RetentionUntilUtc = await RetentionUntilAsync(source.CompanyId, snapshot.NativeCreatedAtUtc, ct);
        context.EngineSnapshots.Add(snapshot);
        await context.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return snapshot.Id;
    }

    public async Task CaptureAsync(Guid executionId, CancellationToken ct)
    {
        var execution = await context.EngineOperationExecutions.AsNoTracking().SingleAsync(x => x.Id == executionId, ct);
        if (execution.State != "publishing" || execution.NativeCompletedAtUtc == null) throw new InvalidOperationException("engine_catalog.native_not_completed");
        if (execution.Operation is not ("physical-snapshot" or "snapshot"))
            throw new InvalidOperationException("engine_catalog.unsupported_publication_operation");
        using var proof = JsonDocument.Parse(execution.ResultJson!);
        var hash = proof.RootElement.GetProperty("manifestSha256").GetString()!;
        var source = await context.EngineSources.AsNoTracking().SingleAsync(x => x.CompanyId == execution.CompanyId && x.Id == execution.SourceId, ct);
        var target = await ResolvePersistedTargetAsync(execution, source, ct);
        var metadata = await transport.InspectAsync(Selector(source, execution.OperationId, hash, target), ct);
        ValidateMetadata(source, execution.OperationId, metadata, hash);
        await using var tx = await Database.Database.BeginTransactionAsync(ct);
        await LockAsync(execution.CompanyId, ct);
        var snapshot = await context.EngineSnapshots.SingleOrDefaultAsync(x => x.CompanyId == execution.CompanyId && x.Engine == execution.Engine && x.SnapshotId == execution.OperationId, ct);
        if (snapshot == null)
        {
            snapshot = Snapshot(source, execution.OperationId, metadata);
            snapshot.RetentionUntilUtc = await RetentionUntilAsync(execution.CompanyId, snapshot.NativeCreatedAtUtc, ct);
            context.EngineSnapshots.Add(snapshot);
        }
        else if (snapshot.SourceId != source.Id || snapshot.ManifestSha256 != hash || snapshot.State is "deleted" or "deleting")
            throw new InvalidOperationException("engine_catalog.capture_identity_conflict");
        if (!await context.EngineArtifactLeases.AnyAsync(x => x.ExecutionId == execution.Id && x.SnapshotCatalogId == snapshot.Id && x.Kind == "publication" && x.ReleasedAtUtc == null, ct))
            context.EngineArtifactLeases.Add(new EngineArtifactLease { CompanyId = execution.CompanyId, SnapshotCatalogId = snapshot.Id, ExecutionId = execution.Id, Kind = "publication" });
        await context.SaveChangesAsync(ct);
        await context.EngineOperationExecutions.Where(x => x.Id == execution.Id && x.State == "publishing" && x.ClaimId == execution.ClaimId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.SnapshotId, (Guid?)snapshot.Id), ct);
        await tx.CommitAsync(ct);
    }

    public async Task PublishAsync(Guid executionId, CancellationToken ct)
    {
        var execution = await context.EngineOperationExecutions.AsNoTracking().SingleAsync(x => x.Id == executionId, ct);
        if (execution.Operation is not ("physical-snapshot" or "snapshot"))
            throw new InvalidOperationException("engine_catalog.unsupported_publication_operation");
        if (execution.SnapshotId == null || execution.StorageConfigId == null || execution.State != "publishing")
            throw new InvalidOperationException("engine_catalog.publication_reference_missing");
        var snapshot = await context.EngineSnapshots.AsNoTracking().SingleAsync(x => x.Id == execution.SnapshotId && x.CompanyId == execution.CompanyId, ct);
        var source = await context.EngineSources.AsNoTracking().SingleAsync(x => x.Id == snapshot.SourceId && x.CompanyId == snapshot.CompanyId, ct);
        var target = await ResolvePersistedTargetAsync(execution, source, ct);
        EngineSnapshotReplica replica;
        await using (var tx = await Database.Database.BeginTransactionAsync(ct))
        {
            await LockAsync(snapshot.CompanyId, ct);
            if (!await context.EngineArtifactLeases.AnyAsync(x => x.ExecutionId == executionId && x.SnapshotCatalogId == snapshot.Id && x.ReleasedAtUtc == null, ct))
                throw new InvalidOperationException("engine_catalog.publication_lease_missing");
            replica = await context.EngineSnapshotReplicas.SingleOrDefaultAsync(x => x.CompanyId == snapshot.CompanyId &&
                x.SnapshotCatalogId == snapshot.Id && x.StorageConfigId == execution.StorageConfigId, ct) ?? new EngineSnapshotReplica
                { CompanyId = snapshot.CompanyId, SnapshotCatalogId = snapshot.Id, StorageConfigId = execution.StorageConfigId.Value,
                    EncryptedDataKey = store.CreateEncryptedDataKey(), Encrypted = true };
            if (replica.State == "published") return;
            if (replica.State is "deleted" or "deleting") throw new InvalidOperationException("engine_catalog.replica_deleting");
            replica.ObjectKey = ObjectKey(snapshot, replica.Id);
            if (Database.Entry(replica).State == EntityState.Detached) context.EngineSnapshotReplicas.Add(replica);
            await context.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 2 * 1024 * 1024, resumeWriterThreshold: 1024 * 1024));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        async Task Export()
        {
            Exception? error = null;
            // The remote tunnel reads the DbContext while the store reads it too: give the export its own scope.
            using var scope = target is null ? null : services.CreateScope();
            var exporter = scope?.ServiceProvider.GetRequiredService<IEngineArtifactTransport>() ?? transport;
            try { await exporter.ExportAsync(SnapshotSelector(source, snapshot, target), pipe.Writer.AsStream(true), cancellation.Token); }
            catch (Exception ex) { error = ex; throw; }
            finally { await pipe.Writer.CompleteAsync(error); }
        }
        var exporting = Export();
        EngineArtifactBundleReceipt receipt;
        try
        {
            receipt = await store.PublishAsync(Reference(snapshot, replica), pipe.Reader.AsStream(true), cancellation.Token);
            if (receipt.ArchiveConsumed) await exporting;
            else
            {
                // A verified existing commit makes this producer unnecessary, including races.
                cancellation.Cancel();
                await pipe.Reader.CompleteAsync();
                try { await exporting; } catch { }
            }
        }
        catch { cancellation.Cancel(); try { await exporting; } catch { } throw; }
        finally { await pipe.Reader.CompleteAsync(); }
        // The store writes commit marker last and checks it. DB receipt follows verified remote commit.
        await context.EngineSnapshotReplicas.Where(x => x.Id == replica.Id && x.CompanyId == snapshot.CompanyId && x.State != "deleted" && x.State != "deleting")
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "published").SetProperty(x => x.ObjectKey, receipt.ObjectKey)
                .SetProperty(x => x.ObjectVersionId, receipt.ObjectVersionId).SetProperty(x => x.PlaintextSha256, receipt.PlainSha256)
                .SetProperty(x => x.CiphertextSha256, receipt.CipherSha256).SetProperty(x => x.PlaintextBytes, receipt.PlainSizeBytes)
                .SetProperty(x => x.CiphertextBytes, receipt.CipherSizeBytes).SetProperty(x => x.PublishedAtUtc, (DateTime?)DateTime.UtcNow), ct);
    }

    public async Task<EngineJobView> EnqueueRecoveryAsync(Guid companyId, Guid userId, Guid snapshotId, Guid replicaId, CancellationToken ct)
    {
        await AuthorizeAsync(companyId, userId, ct);
        var snapshot = await context.EngineSnapshots.AsNoTracking().SingleOrDefaultAsync(x => x.Id == snapshotId && x.CompanyId == companyId && x.State != "deleted" && x.State != "deleting", ct)
            ?? throw new ForbiddenException();
        if (!await context.EngineSnapshotReplicas.AsNoTracking().AnyAsync(x => x.Id == replicaId && x.CompanyId == companyId && x.SnapshotCatalogId == snapshotId && x.State == "published" && x.Encrypted, ct))
            throw new ForbiddenException();
        var mediator = (IMediator)services.GetService(typeof(IMediator))!;
        return await mediator.Send(new EnqueueEngineJobCommand(new(companyId, userId, snapshot.SourceId, snapshot.Engine, "recover-local",
            JsonSerializer.SerializeToElement(new { snapshotId = snapshot.SnapshotId, replicaId }), null, false)), ct);
    }

    public async Task RecoverForExecutionAsync(EngineJobClaim claim, CancellationToken ct)
    {
        var execution = await context.EngineOperationExecutions.AsNoTracking().SingleAsync(x => x.JobExecutionId == claim.JobId && x.ClaimId == claim.ClaimId, ct);
        if (execution.SnapshotId == null) return;
        await RecoverSnapshotForExecutionAsync(claim, execution, execution.SnapshotId.Value, ct);
    }

    private async Task RecoverSnapshotForExecutionAsync(EngineJobClaim claim, EngineOperationExecution execution, Guid id, CancellationToken ct)
    {
        var snapshot = await context.EngineSnapshots.AsNoTracking().SingleAsync(x => x.Id == id && x.CompanyId == claim.CompanyId &&
            x.SourceId == claim.SourceId && x.State != "deleting" && x.State != "deleted", ct);
        var source = await context.EngineSources.AsNoTracking().SingleAsync(x => x.Id == claim.SourceId && x.CompanyId == claim.CompanyId, ct);
        var target = await ResolvePersistedTargetAsync(execution, source, ct);
        // An explicit replica recovery must authenticate and consume that replica,
        // even when a valid local copy already exists. Local presence is only a
        // shortcut for native operations that did not request remote recovery.
        if (claim.Operation != "recover-local")
        {
            try
            {
                var metadata = await transport.InspectAsync(SnapshotSelector(source, snapshot, target), ct);
                ValidateMetadata(source, snapshot.SnapshotId, metadata, snapshot.ManifestSha256);
                return;
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { }
        }
        Guid? requestedReplica = null;
        if (claim.Operation == "recover-local")
        {
            var encryption = (IEncryptionService)services.GetService(typeof(IEncryptionService))!;
            using var parameters = JsonDocument.Parse(encryption.Decrypt(claim.EncryptedParameters));
            requestedReplica = parameters.RootElement.GetProperty("replicaId").GetGuid();
        }
        var replica = await context.EngineSnapshotReplicas.AsNoTracking().Where(x => x.CompanyId == claim.CompanyId && x.SnapshotCatalogId == snapshot.Id &&
                x.State == "published" && x.Encrypted && (requestedReplica == null || x.Id == requestedReplica))
            .OrderByDescending(x => x.PublishedAtUtc).FirstOrDefaultAsync(ct) ?? throw new InvalidOperationException("engine_catalog.no_published_replica");
        if (await context.EngineOperationExecutions.Where(x => x.Id == execution.Id && x.State == "executing" && x.ClaimId == claim.ClaimId && x.NativeDispatchedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "recovering").SetProperty(x => x.ClaimExpiresAtUtc, (DateTime?)DateTime.UtcNow.AddHours(13)), ct) != 1)
            throw new InvalidOperationException("engine_job.recovery_claim_lost");
        // Import sees no bytes until RecoverAsync has authenticated the full terminal frame and receipt.
        var path = Path.Combine(Path.GetTempPath(), $"dunckops-recover-{Guid.NewGuid():N}");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None,
            Options = FileOptions.Asynchronous | FileOptions.DeleteOnClose, BufferSize = 65536 };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        await using var archive = new FileStream(path, options);
        await store.RecoverAsync(Reference(snapshot, replica), Receipt(replica), archive, ct);
        archive.Position = 0;
        var imported = await transport.ImportAsync(SnapshotSelector(source, snapshot, target), archive, ct);
        ValidateMetadata(source, snapshot.SnapshotId, imported, snapshot.ManifestSha256);
        if (await context.EngineOperationExecutions.Where(x => x.Id == execution.Id && x.State == "recovering" && x.ClaimId == claim.ClaimId && x.NativeDispatchedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "executing").SetProperty(x => x.ClaimExpiresAtUtc, (DateTime?)DateTime.UtcNow.AddHours(4)), ct) != 1)
            throw new InvalidOperationException("engine_job.recovery_claim_lost");
    }

    public async Task ApplyRetentionAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var blocked = new List<Guid>();
        var limits = await (from source in context.EngineSources.AsNoTracking()
            join database in context.DatabaseInstances.AsNoTracking() on source.DatabaseInstanceId equals database.Id
            where source.IsActive && (database.NativeMaxBackupMiB != null || context.Alerts.Any(a => a.ResourceId == database.Id &&
                a.Type == DunckOps.Domain.Enums.AlertType.BackupSizeExceeded && a.ResolvedAt == null))
            select new { source.CompanyId, SourceId = source.Id, database.Id, database.Name, database.NativeMaxBackupMiB }).ToListAsync(ct);
        foreach (var rule in limits)
        {
            var oversized = rule.NativeMaxBackupMiB is { } limit
                ? await context.EngineSnapshots.AsNoTracking().Where(s => s.CompanyId == rule.CompanyId && s.SourceId == rule.SourceId &&
                    s.State != "deleted" && s.SizeBytes > limit * 1048576L).OrderByDescending(s => s.CreatedAt)
                    .Select(s => new { s.SnapshotId, s.SizeBytes }).FirstOrDefaultAsync(ct) : null;
            await BackupSizeAlert.UpdateAsync(context, notifications, rule.CompanyId, rule.Id, rule.Name, oversized?.SnapshotId,
                oversized?.SizeBytes, rule.NativeMaxBackupMiB, ct);
            if (oversized != null) blocked.Add(rule.SourceId);
        }
        await ApplyNativeGfsAsync(now, blocked, ct);
        var expired = await context.EngineSnapshots.AsNoTracking().Where(x => !blocked.Contains(x.SourceId) && x.RetentionUntilUtc != null && x.RetentionUntilUtc < now &&
            (x.State == "available" || x.State == "deletion_failed" || x.State == "deleting"))
            .OrderBy(x => x.RetentionUntilUtc).Take(50).ToListAsync(ct);
        await DeleteSnapshotsAsync(expired, false, ct);
    }

    // Native GFS: snapshots outside the rule expire now; kept ones keep their retention date (never extended).
    // Leased snapshots (base of a live chain, running restores) are still protected by DeleteSnapshotsAsync.
    private async Task ApplyNativeGfsAsync(DateTime now, List<Guid> blocked, CancellationToken ct)
    {
        var rules = await (from source in context.EngineSources.AsNoTracking()
            join database in context.DatabaseInstances.AsNoTracking() on source.DatabaseInstanceId equals database.Id
            where database.NativeGfsDaily != null && source.IsActive && !blocked.Contains(source.Id)
            select new { SourceId = source.Id, source.CompanyId, Daily = database.NativeGfsDaily!.Value,
                Weekly = database.NativeGfsWeekly ?? 0, Monthly = database.NativeGfsMonthly ?? 0, Hourly = database.NativeGfsHourly ?? 0, Yearly = database.NativeGfsYearly ?? 0 }).ToListAsync(ct);
        foreach (var rule in rules)
        {
            var snapshots = await context.EngineSnapshots.AsNoTracking()
                .Where(s => s.CompanyId == rule.CompanyId && s.SourceId == rule.SourceId && s.State == "available" && s.RestoreValidated)
                .OrderByDescending(s => s.CreatedAt).Select(s => new { s.Id, s.CreatedAt }).ToListAsync(ct);
            var keep = DunckOps.Application.Common.GfsRetention.Select(snapshots.Select(s => s.CreatedAt).ToList(), rule.Daily, rule.Weekly, rule.Monthly, rule.Hourly, rule.Yearly).Keep;
            var drop = snapshots.Where((_, i) => !keep.Contains(i)).Select(s => s.Id).ToList();
            if (drop.Count == 0) continue;
            await context.EngineSnapshots.Where(s => drop.Contains(s.Id) && (s.RetentionUntilUtc == null || s.RetentionUntilUtc > now))
                .ExecuteUpdateAsync(x => x.SetProperty(s => s.RetentionUntilUtc, (DateTime?)now.AddSeconds(-1)), ct); // expires in this same pass
        }
    }

    public async Task<List<Guid>> PrepareSourceDeletionAsync(Guid companyId, Guid userId,
        IReadOnlyCollection<Guid> databaseIds, bool deactivate, CancellationToken ct)
    {
        await AuthorizeAsync(companyId, userId, ct);
        await using var tx = await Database.Database.BeginTransactionAsync(ct);
        await LockAsync(companyId, ct);
        await using var quotaLease = await quotaLock.AcquireAsync(companyId, ct);
        var sourceIds = await context.EngineSources.AsNoTracking()
            .Where(s => s.CompanyId == companyId && s.DatabaseInstanceId.HasValue && databaseIds.Contains(s.DatabaseInstanceId.Value))
            .Select(s => s.Id).ToListAsync(ct);
        var retained = await IsRetainedAsync(companyId, sourceIds, ignoreLiveCollectors: false, ct);
        if (retained)
            throw new BusinessException(LocalizedText.Select(
                "Encerre coletores e reconcilie operações e destinos retidos antes de excluir o banco.",
                "Stop collectors and reconcile operations and retained targets before deleting the database."), "database.native_resources_retained");
        if (deactivate)
        {
            var sources = await context.EngineSources.Where(s => sourceIds.Contains(s.Id) && s.CompanyId == companyId).ToListAsync(ct);
            foreach (var source in sources) { source.State = "deleting"; source.Deactivate(); }
            await context.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return sourceIds;
    }

    private async Task<bool> IsRetainedAsync(Guid companyId, List<Guid> sourceIds, bool ignoreLiveCollectors, CancellationToken ct)
    {
        var retained = await context.EngineOperationExecutions.AsNoTracking().AnyAsync(e => e.CompanyId == companyId &&
            (sourceIds.Contains(e.SourceId) || e.TargetReservationSourceId.HasValue && sourceIds.Contains(e.TargetReservationSourceId.Value)) &&
            e.State != "completed" && e.State != "failed" && e.State != "cancelled", ct)
            || await context.EngineActors.AsNoTracking().AnyAsync(a => a.CompanyId == companyId && sourceIds.Contains(a.SourceId) &&
                a.State != "stopped" && a.State != "removed" &&
                !(ignoreLiveCollectors && a.Kind == "collector" && (a.Engine == "cassandra" || a.Engine == "mysql" || a.Engine == "mariadb" || a.Engine == "mongodb")) &&
                !((a.Engine == "cassandra" || a.Engine == "mysql" || a.Engine == "mariadb" || a.Engine == "mongodb") && a.Kind == "collector" && a.State == "failed"), ct)
            || await context.EngineSources.AsNoTracking().AnyAsync(s => s.CompanyId == companyId &&
                s.OriginSourceId.HasValue && sourceIds.Contains(s.OriginSourceId.Value) &&
                (s.IsActive || s.State == "reserved" || s.State == "reconciliation_required"), ct);
        retained = retained || await context.EngineArtifactLeases.AsNoTracking().AnyAsync(l => l.CompanyId == companyId &&
            l.ReleasedAtUtc == null &&
            // The live collector holds its own lease on the base snapshot; stopping it releases that lease.
            !(ignoreLiveCollectors && l.Kind == "collector" && l.ActorId != null && context.EngineActors.Any(a => a.CompanyId == companyId &&
                a.ActorId == l.ActorId && a.Kind == "collector" && sourceIds.Contains(a.SourceId) &&
                (a.Engine == "cassandra" || a.Engine == "mysql" || a.Engine == "mariadb" || a.Engine == "mongodb"))) &&
            context.EngineSnapshots.Any(s => s.CompanyId == companyId && s.Id == l.SnapshotCatalogId && sourceIds.Contains(s.SourceId)), ct);
        return retained;
    }

    // Same checks as PrepareSourceDeletionAsync, minus the native log collectors the caller stops next:
    // a deletion that would be refused must not stop collection first and leave the database without PITR.
    public async Task EnsureSourceDeletableAsync(Guid companyId, Guid userId, IReadOnlyCollection<Guid> databaseIds, CancellationToken ct)
    {
        await AuthorizeAsync(companyId, userId, ct);
        var sourceIds = await context.EngineSources.AsNoTracking()
            .Where(s => s.CompanyId == companyId && s.DatabaseInstanceId.HasValue && databaseIds.Contains(s.DatabaseInstanceId.Value))
            .Select(s => s.Id).ToListAsync(ct);
        // An operation still running (e.g. chain renewal after a restart) ends by itself: say "wait", not "reconcile".
        if (await context.EngineOperationExecutions.AsNoTracking().AnyAsync(e => e.CompanyId == companyId &&
                (sourceIds.Contains(e.SourceId) || e.TargetReservationSourceId.HasValue && sourceIds.Contains(e.TargetReservationSourceId.Value)) &&
                e.State != "completed" && e.State != "failed" && e.State != "cancelled" && e.State != "completion_unknown", ct))
            throw new ConflictException(LocalizedText.Select(
                "Uma operação de proteção está em andamento neste banco (por exemplo, a renovação da cadeia após um reinício). Aguarde alguns minutos e tente excluir novamente.",
                "A protection operation is running on this database (for example, chain renewal after a restart). Wait a few minutes and try deleting again."),
                "database.native_operation_running");
        if (await IsRetainedAsync(companyId, sourceIds, ignoreLiveCollectors: true, ct))
            throw new BusinessException(LocalizedText.Select(
                "Encerre coletores e reconcilie operações e destinos retidos antes de excluir o banco.",
                "Stop collectors and reconcile operations and retained targets before deleting the database."), "database.native_resources_retained");
    }

    public async Task DeleteSourceArtifactsAsync(Guid companyId, Guid userId, Guid sourceId, CancellationToken ct)
    {
        await AuthorizeAsync(companyId, userId, ct);
        var source = await context.EngineSources.AsNoTracking().SingleOrDefaultAsync(s => s.CompanyId == companyId && s.Id == sourceId, ct)
            ?? throw new ForbiddenException();
        if (source.IsActive) throw new InvalidOperationException("engine_catalog.source_must_be_inactive");
        var snapshots = await context.EngineSnapshots.AsNoTracking()
            .Where(s => s.CompanyId == companyId && s.SourceId == sourceId && s.State != "deleted")
            .OrderBy(s => s.NativeCreatedAtUtc).ToListAsync(ct);
        await DeleteSnapshotsAsync(snapshots, true, ct);
    }

    private async Task DeleteSnapshotsAsync(List<EngineSnapshot> snapshots, bool explicitDeletion, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        foreach (var snapshot in snapshots)
        {
            // Serialize deletion and lease admission for the whole operation. A crash releases
            // this transaction lock; cataloged deletes are idempotent on the next pass.
            await using var tx = await Database.Database.BeginTransactionAsync(ct);
            await LockAsync(snapshot.CompanyId, ct);
            if (explicitDeletion && await context.EngineOperationExecutions.AsNoTracking().AnyAsync(e => e.CompanyId == snapshot.CompanyId &&
                e.SourceId == snapshot.SourceId && e.State != "completed" && e.State != "failed" && e.State != "cancelled", ct))
                throw new InvalidOperationException("engine_catalog.operation_reconciliation_required");
            if (await context.EngineArtifactLeases.AnyAsync(x => x.CompanyId == snapshot.CompanyId && x.SnapshotCatalogId == snapshot.Id && x.ReleasedAtUtc == null, ct)) { if (explicitDeletion) throw new InvalidOperationException("engine_catalog.artifact_leased"); continue; }
            if (await context.EngineActors.AnyAsync(x => x.CompanyId == snapshot.CompanyId && x.SnapshotId == snapshot.Id && (x.State != "stopped" && x.State != "removed" && !((snapshot.Engine == "cassandra" || snapshot.Engine == "mysql" || snapshot.Engine == "mariadb" || snapshot.Engine == "mongodb") && x.State == "failed")), ct)) { if (explicitDeletion) throw new InvalidOperationException("engine_catalog.actor_retained"); continue; }
            if (await context.EngineSnapshots.Where(x => x.Id == snapshot.Id && (explicitDeletion || x.RetentionUntilUtc < now) &&
                    (x.State == "available" || x.State == "deletion_failed" || x.State == "deleting"))
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "deleting"), ct) != 1) { if (explicitDeletion) throw new InvalidOperationException("engine_catalog.snapshot_reconciliation_required"); continue; }
            try
            {
                var source = await context.EngineSources.AsNoTracking().SingleAsync(x => x.Id == snapshot.SourceId && x.CompanyId == snapshot.CompanyId, ct);
                var target = await ResolveSourceTargetAsync(source, ct);
                if (snapshot.Engine is "mysql" or "mariadb" or "mongodb" or "cassandra")
                {
                    var collectors = await context.EngineActors.AsNoTracking().Where(a => a.CompanyId == snapshot.CompanyId &&
                        a.SourceId == snapshot.SourceId && a.SnapshotId == snapshot.Id && a.Kind == "collector" && (a.State == "stopped" || (snapshot.Engine == "cassandra" || snapshot.Engine == "mysql" || snapshot.Engine == "mariadb" || snapshot.Engine == "mongodb") && a.State == "failed")).ToListAsync(ct);
                    foreach (var collector in collectors)
                    {
                        var selector = new EngineArtifactSelector(snapshot.CompanyId, snapshot.Engine, "logs", snapshot.SnapshotId,
                            collector.ActorId, null, source.ContainerId) { Target = target };
                        EngineArtifactMetadata? sealedCollection = null;
                        try { sealedCollection = await transport.InspectAsync(selector, ct); }
                        // A failed Cassandra collector refused at admission never created a collection: nothing to delete.
                        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound && snapshot.Engine == "cassandra" && collector.State == "failed") { }
                        if (sealedCollection is not null)
                            await transport.DeleteAsync(selector with { ExpectedManifestSha256 = sealedCollection.ManifestSha256 }, ct);
                        await context.EngineActors.Where(a => a.Id == collector.Id && a.CompanyId == snapshot.CompanyId && (a.State == "stopped" || (snapshot.Engine == "cassandra" || snapshot.Engine == "mysql" || snapshot.Engine == "mariadb" || snapshot.Engine == "mongodb") && a.State == "failed"))
                            .ExecuteUpdateAsync(s => s.SetProperty(a => a.State, "removed").SetProperty(a => a.LastSeenAtUtc, (DateTime?)DateTime.UtcNow), ct);
                    }
                }
                var replicas = await context.EngineSnapshotReplicas.AsNoTracking().Where(x => x.SnapshotCatalogId == snapshot.Id && x.CompanyId == snapshot.CompanyId && x.State != "deleted").ToListAsync(ct);
                foreach (var replica in replicas)
                {
                    if (replica.State != "published") throw new InvalidOperationException("engine_catalog.replica_reconciliation_required");
                    await store.DeleteAsync(Reference(snapshot, replica), Receipt(replica), ct);
                    await context.EngineSnapshotReplicas.Where(x => x.Id == replica.Id && x.CompanyId == snapshot.CompanyId)
                        .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "deleted"), ct);
                }
                try { await transport.DeleteAsync(SnapshotSelector(source, snapshot, target), ct); }
                catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { }
                await context.EngineSnapshots.Where(x => x.Id == snapshot.Id && x.State == "deleting")
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "deleted"), ct);
                await tx.CommitAsync(ct);
            }
            catch
            {
                await context.EngineSnapshots.Where(x => x.Id == snapshot.Id && x.State == "deleting")
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, "deletion_failed"), CancellationToken.None);
                await tx.CommitAsync(CancellationToken.None);
                if (explicitDeletion) throw;
            }
        }
    }

    // Default retention for native snapshots without a GFS rule: NATIVE_SNAPSHOT_RETENTION_DAYS (default 30; 0 keeps them until deleted).
    private Task<DateTime?> RetentionUntilAsync(Guid companyId, DateTime createdAt, CancellationToken ct)
    {
        var days = int.TryParse(configuration["NATIVE_SNAPSHOT_RETENTION_DAYS"], out var configured) ? configured : 30;
        return Task.FromResult<DateTime?>(days is > 0 and <= 36500 ? createdAt.AddDays(days) : null);
    }

    private async Task AuthorizeAsync(Guid companyId, Guid userId, CancellationToken ct)
    {
        if (!await authorization.HasRoleAtLeastAsync(companyId, userId, "admin", ct) ||
            !await context.Users.AsNoTracking().AnyAsync(x => x.Id == userId && x.IsActive && x.Status == DunckOps.Domain.Enums.UserStatus.Active, ct))
            throw new ForbiddenException();
    }

    private Task LockAsync(Guid companyId, CancellationToken ct) => Database.Database.ExecuteSqlInterpolatedAsync(
        $"SELECT pg_advisory_xact_lock({BitConverter.ToInt64(companyId.ToByteArray(), 0)})", ct);

    private static EngineSnapshot Snapshot(EngineSource source, Guid id, EngineArtifactMetadata metadata) => new()
    {
        CompanyId = source.CompanyId, ProjectId = source.ProjectId, SourceId = source.Id, SnapshotId = id, Engine = source.Engine,
        Format = metadata.Format, ManifestSha256 = metadata.ManifestSha256, ManifestJson = metadata.Manifest.GetRawText(),
        NativeRelativePath = metadata.RelativePath, SizeBytes = metadata.SizeBytes,
        NativeCreatedAtUtc = DateTime.UtcNow,
        State = "available"
    };

    private static void ValidateMetadata(EngineSource source, Guid id, EngineArtifactMetadata metadata, string? expectedHash)
    {
        var m = metadata.Manifest;
        var expectedFormat = source.Engine switch
        {
            "mysql" => "mysql-physical-prepared",
            "mariadb" => "mariadb-physical-prepared",
            "mongodb" => "mongodump-directory-with-oplog",
            "cassandra" => "cassandra-keyspace-snapshot",
            _ => throw new InvalidDataException("engine_catalog.metadata_engine_invalid")
        };
        if (metadata.Format != expectedFormat) throw new InvalidDataException("engine_catalog.metadata_format_invalid");
        if (metadata.ManifestSha256.Length != 64 || !metadata.ManifestSha256.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') ||
            expectedHash != null && metadata.ManifestSha256 != expectedHash || metadata.SizeBytes < 0 || m.ValueKind != JsonValueKind.Object ||
            m.GetProperty("companyId").GetGuid() != source.CompanyId || m.GetProperty("snapshotId").GetGuid() != id ||
            m.GetProperty("engine").GetString() != source.Engine || m.GetProperty("sourceContainerId").GetString() != source.ContainerId)
            throw new InvalidDataException("engine_catalog.metadata_identity_mismatch");
        var expectedPath = source.Engine switch
        {
            "mysql" or "mariadb" => $"physical-snapshots/{source.CompanyId:N}/{id:N}",
            "mongodb" => $"mongodb/{source.CompanyId:D}/snapshots/{id:D}",
            "cassandra" => $"cassandra/{source.CompanyId:D}/snapshots/{id:D}",
            _ => throw new InvalidDataException("engine_catalog.metadata_engine_invalid")
        };
        // Relative path must be agent-derived, tenant/native-ID anchored, never client-selected.
        if (metadata.RelativePath != expectedPath)
            throw new InvalidDataException("engine_catalog.metadata_path_invalid");
    }

    private static EngineArtifactSelector Selector(EngineSource source, Guid snapshotId, string? hash, ServerAgentExecutionTarget? target = null) =>
        new(source.CompanyId, source.Engine, "snapshot", snapshotId, null, hash, source.ContainerId)
        {
            Target = target
        };
    private static EngineArtifactSelector SnapshotSelector(EngineSource source, EngineSnapshot snapshot, ServerAgentExecutionTarget? target = null)
        => Selector(source, snapshot.SnapshotId, snapshot.ManifestSha256, target);
    private static EngineArtifactReplicaReference Reference(EngineSnapshot snapshot, EngineSnapshotReplica replica) =>
        new(snapshot.CompanyId, snapshot.ProjectId, replica.StorageConfigId, snapshot.Engine, snapshot.SourceId, snapshot.SnapshotId,
            replica.Id, snapshot.ManifestSha256, replica.EncryptedDataKey ?? throw new InvalidOperationException("engine_catalog.data_key_missing"));
    private static EngineArtifactBundleReceipt Receipt(EngineSnapshotReplica replica) => new(replica.ObjectKey,
        replica.PlaintextSha256 ?? "", replica.CiphertextSha256 ?? "", replica.PlaintextBytes, replica.CiphertextBytes, replica.ObjectVersionId);
    private static string ObjectKey(EngineSnapshot snapshot, Guid replicaId) =>
        $"engine-artifacts/v1/{snapshot.CompanyId:N}/{snapshot.Engine}/{snapshot.SourceId:N}/{snapshot.SnapshotId:N}/{replicaId:N}/bundle.aesgcm";
}
