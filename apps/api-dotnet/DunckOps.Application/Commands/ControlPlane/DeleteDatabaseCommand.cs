using DunckOps.Application.Common.Helpers;
using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Services;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

public record DeleteDatabaseCommand(Guid CompanyId, Guid UserId, Guid DatabaseId, bool RemoveFromDocker = false, bool DeleteBranches = false, bool DeleteStorageContent = false) : IRequest<bool>;

public class DeleteDatabaseCommandHandler : IRequestHandler<DeleteDatabaseCommand, bool>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;
    private readonly IDockerAgentRunner _dockerRunner;
    private readonly IStorageService _storageService;
    private readonly IEngineDbContext _engineContext;
    private readonly IEngineCatalogService _engineCatalog;
    private readonly ISender _sender;
    private readonly IRemoteEngineProvisioner _remoteProvisioner;
    private readonly IEngineJobPersistence? _enginePersistence;
    private readonly ILogicalBackupService? _logicalBackups;

    public DeleteDatabaseCommandHandler(
        IApplicationDbContext context,
        IAuthorizationService authorizationService,
        IDockerAgentRunner dockerRunner,
        IStorageService storageService,
        IEngineDbContext engineContext,
        IEngineCatalogService engineCatalog,
        ISender sender,
        IRemoteEngineProvisioner remoteProvisioner,
        IEngineJobPersistence? enginePersistence = null,
        ILogicalBackupService? logicalBackups = null)
    {
        _logicalBackups = logicalBackups;
        _sender = sender;
        _remoteProvisioner = remoteProvisioner;
        _enginePersistence = enginePersistence;
        _context = context;
        _authorizationService = authorizationService;
        _dockerRunner = dockerRunner;
        _storageService = storageService;
        _engineContext = engineContext;
        _engineCatalog = engineCatalog;
    }

    public async Task<bool> Handle(DeleteDatabaseCommand request, CancellationToken cancellationToken)
    {
        if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
        {
            throw new ForbiddenException();
        }

        var database = await _context.DatabaseInstances
            .FirstOrDefaultAsync(d => d.Id == request.DatabaseId && d.CompanyId == request.CompanyId, cancellationToken);

        if (database == null) return false;

        var clones = await _context.DatabaseInstances
            .Where(d => d.ClonedFromId == database.Id && d.CompanyId == request.CompanyId)
            .ToListAsync(cancellationToken);

        if (request.DeleteStorageContent && clones.Count > 0 && !request.DeleteBranches)
        {
            throw new BusinessException(
                LocalizedText.Select("Não é possível excluir o conteúdo do storage enquanto existirem branches vinculadas. Exclua as branches junto com o banco ou mantenha o conteúdo no storage.", "Storage content cannot be deleted while linked branches exist. Delete the branches together with the database or keep the content in storage."),
                "database.delete_storage_has_branches");
        }

        var selectedDatabases = request.DeleteBranches ? clones.Append(database).ToList() : new[] { database }.ToList();
        var selectedIds = selectedDatabases.Select(d => d.Id).ToList();
        if (request.DeleteStorageContent && !request.RemoveFromDocker && selectedDatabases.Any(d => d.Provider is DatabaseProvider.Docker or DatabaseProvider.DockerClone or DatabaseProvider.RemoteAgent))
            throw new BusinessException(LocalizedText.Select(
                "Remova a instância junto com os dados para impedir novos arquivos após a limpeza.",
                "Remove the instance together with its data to prevent new files after cleanup."), "database.delete_storage_requires_stop");
        // Logical dumps live under their own key prefix, outside the database's storage folder: delete them explicitly,
        // and never while one is still being written (it would land after the cleanup as an orphan).
        if (request.DeleteStorageContent && await _context.LogicalBackups.AnyAsync(b => selectedIds.Contains(b.DatabaseInstanceId) &&
                (b.Status == "pending" || b.Status == "running"), cancellationToken))
            throw new ConflictException(LocalizedText.Select(
                "Aguarde o backup lógico em andamento terminar antes de excluir o banco com o conteúdo do storage.",
                "Wait for the running logical backup to finish before deleting the database together with its storage content."), "logical_backup.in_progress");
        if (_enginePersistence != null && selectedDatabases.Any(d => d.Engine == DatabaseEngine.Mongodb))
        {
            var mongoSourceIds = await _engineContext.EngineSources.AsNoTracking()
                .Where(s => s.CompanyId == request.CompanyId && s.Engine == "mongodb" && s.DatabaseInstanceId.HasValue && selectedIds.Contains(s.DatabaseInstanceId.Value))
                .Select(s => s.Id).ToListAsync(cancellationToken);
            foreach (var sourceId in mongoSourceIds)
                await _enginePersistence.ReconcileAbsentMongoSnapshotsAsync(request.CompanyId, sourceId, cancellationToken);
        }
        await _engineCatalog.EnsureSourceDeletableAsync(request.CompanyId, request.UserId, selectedIds, cancellationToken);
        await StopLiveCollectorsAsync(request, selectedIds, cancellationToken);
        var sourceIds = await _engineCatalog.PrepareSourceDeletionAsync(request.CompanyId, request.UserId, selectedIds,
            request.RemoveFromDocker || request.DeleteStorageContent, cancellationToken);
        // A database leaving DunckOps also closes its internet access (the container may stay; the open port must not).
        foreach (var selected in selectedDatabases.Where(d => d.PublicAccessEnabled && d.Provider is DatabaseProvider.Docker or DatabaseProvider.DockerClone))
        {
            try { await _dockerRunner.SetPublicAccessAsync(selected.ResolveContainerName(), false, 1, null, null, cancellationToken); }
            catch (DunckOps.Domain.Exceptions.BusinessException ex) when (ex.Code == "public_access.container_not_found") { }
        }
        if (request.RemoveFromDocker)
        {
            foreach (var selected in selectedDatabases.Where(d => d.Provider != DatabaseProvider.RemoteAgent))
                await DedicatedAgentOperationGuard.RejectGlobalMutationAsync(_engineContext.ServerAgentBindings, request.CompanyId, selected.ServerId, cancellationToken);
            foreach (var selected in selectedDatabases.Where(d => d.Provider is DatabaseProvider.Docker or DatabaseProvider.DockerClone))
                await _dockerRunner.StopAndRemoveContainerAsync(selected.ResolveContainerName(), removeVolumes: true, cancellationToken);
            foreach (var selected in selectedDatabases.Where(d => d.Provider == DatabaseProvider.RemoteAgent))
            {
                var binding = await _engineContext.ServerAgentBindings.AsNoTracking().SingleOrDefaultAsync(b => b.CompanyId == request.CompanyId &&
                    b.ServerId == selected.ServerId && b.IsActive && b.State == "active", cancellationToken)
                    ?? throw new ForbiddenException(LocalizedText.Select("O servidor deste banco não tem agente ativo. Reconecte o agente antes de remover o contêiner.",
                        "This database's server has no active agent. Reconnect the agent before removing the container."), "server_agent.binding_not_active");
                await _remoteProvisioner.RemoveAsync(new ServerAgentExecutionTarget(request.CompanyId, binding.ServerId, binding.Id, binding.AgentInstanceId, binding.Revision),
                    selected.ResolveContainerName(), cancellationToken);
            }
        }

        if (request.DeleteStorageContent)
        {
            foreach (var sourceId in sourceIds)
                await _engineCatalog.DeleteSourceArtifactsAsync(request.CompanyId, request.UserId, sourceId, cancellationToken);
            var databasesToDelete = clones.Append(database).ToList();
            if (!request.DeleteBranches)
            {
                databasesToDelete = new[] { database }.ToList();
            }

            var databaseIds = databasesToDelete.Select(d => d.Id).ToList();
            if (_logicalBackups != null)
            {
                var logicalBackupIds = await _context.LogicalBackups.AsNoTracking()
                    .Where(b => b.CompanyId == request.CompanyId && databaseIds.Contains(b.DatabaseInstanceId))
                    .Select(b => b.Id).ToListAsync(cancellationToken);
                foreach (var logicalBackupId in logicalBackupIds)
                    await _logicalBackups.DeleteAsync(request.CompanyId, logicalBackupId, cancellationToken);
            }
            var storageConfigIds = new HashSet<Guid>(databasesToDelete
                .Where(d => d.StorageConfigId.HasValue)
                .Select(d => d.StorageConfigId!.Value));

            storageConfigIds.UnionWith(await _context.Backups
                .Where(b => databaseIds.Contains(b.DatabaseInstanceId) && b.StorageConfigId.HasValue)
                .Select(b => b.StorageConfigId!.Value)
                .ToListAsync(cancellationToken));
            storageConfigIds.UnionWith(await _context.WalArchiveArtifacts
                .Where(a => databaseIds.Contains(a.DatabaseInstanceId))
                .Select(a => a.StorageConfigId)
                .ToListAsync(cancellationToken));

            var storageConfigs = await _context.StorageConfigs
                .Include(s => s.AccessKeySecret)
                .Include(s => s.SecretKeySecret)
                .Where(s => s.CompanyId == request.CompanyId && storageConfigIds.Contains(s.Id))
                .ToListAsync(cancellationToken);

            var replicaStorageIds = storageConfigs
                .Where(s => s.ReplicationStorageConfigId.HasValue)
                .Select(s => s.ReplicationStorageConfigId!.Value)
                .ToList();
            if (replicaStorageIds.Count > 0)
            {
                storageConfigs.AddRange(await _context.StorageConfigs
                    .Include(s => s.AccessKeySecret)
                    .Include(s => s.SecretKeySecret)
                    .Where(s => s.CompanyId == request.CompanyId && replicaStorageIds.Contains(s.Id))
                    .ToListAsync(cancellationToken));
            }

            foreach (var storageConfig in storageConfigs.DistinctBy(s => s.Id))
            {
                foreach (var databaseToDelete in databasesToDelete)
                {
                    await _storageService.DeleteDatabaseContentAsync(storageConfig, databaseToDelete.Name, cancellationToken);
                }
            }
        }

        if (request.DeleteBranches)
        {
            foreach (var clone in clones)
            {
                var restoreJobsTargetingClone = await _context.RestoreJobs
                    .Where(r => r.CompanyId == request.CompanyId && r.TargetDatabaseId == clone.Id)
                    .ToListAsync(cancellationToken);
                foreach (var restoreJob in restoreJobsTargetingClone)
                {
                    restoreJob.TargetDatabaseId = null;
                }

                var backupPoliciesForClone = await _context.BackupPolicys
                    .Where(p => p.CompanyId == request.CompanyId && p.DatabaseInstanceId == clone.Id)
                    .ToListAsync(cancellationToken);
                foreach (var backupPolicy in backupPoliciesForClone)
                {
                    backupPolicy.DatabaseInstanceId = null;
                }

                await DetachEngineSourcesAsync(request.CompanyId, clone.Id, cancellationToken);
                await ResolveAlertsAsync(request.CompanyId, clone.Id, cancellationToken);
                _context.DatabaseInstances.Remove(clone);
            }
        }
        else
        {
            foreach (var clone in clones)
            {
                clone.DisconnectFromParent();
            }
        }

        var restoreJobsTargetingDatabase = await _context.RestoreJobs
            .Where(r => r.CompanyId == request.CompanyId && r.TargetDatabaseId == request.DatabaseId)
            .ToListAsync(cancellationToken);

        foreach (var restoreJob in restoreJobsTargetingDatabase)
        {
            restoreJob.TargetDatabaseId = null;
        }

        var backupPoliciesForDatabase = await _context.BackupPolicys
            .Where(p => p.CompanyId == request.CompanyId && p.DatabaseInstanceId == request.DatabaseId)
            .ToListAsync(cancellationToken);

        foreach (var backupPolicy in backupPoliciesForDatabase)
        {
            backupPolicy.DatabaseInstanceId = null;
        }

        await DetachEngineSourcesAsync(request.CompanyId, database.Id, cancellationToken);
        await ResolveAlertsAsync(request.CompanyId, database.Id, cancellationToken);
        _context.DatabaseInstances.Remove(database);
        await _context.SaveChangesAsync(cancellationToken);

        return true;
    }

    private async Task DetachEngineSourcesAsync(Guid companyId, Guid databaseId, CancellationToken ct)
    {
        // Engine sources own their native history and retained resources independently.
        // Clear only the optional database association; do not cascade-delete that history.
        var sources = await _engineContext.EngineSources
            .Where(s => s.CompanyId == companyId && s.DatabaseInstanceId == databaseId)
            .ToListAsync(ct);
        foreach (var source in sources)
        {
            source.DatabaseInstanceId = null;
            if (source.State == "deleting") source.State = "active";
            source.MarkAsUpdated();
        }
    }

    // Deleting a database ends its protection: stop live binlog/oplog/commitlog collectors with the same command the
    // Engine operations screen uses, so the user is not sent there first. Failures fall through to the retention check.
    private async Task StopLiveCollectorsAsync(DeleteDatabaseCommand request, List<Guid> databaseIds, CancellationToken ct)
    {
        var collectors = await (from actor in _engineContext.EngineActors.AsNoTracking()
            join source in _engineContext.EngineSources.AsNoTracking() on actor.SourceId equals source.Id
            where actor.CompanyId == request.CompanyId && source.CompanyId == request.CompanyId && actor.Kind == "collector" &&
                source.DatabaseInstanceId.HasValue && databaseIds.Contains(source.DatabaseInstanceId.Value) &&
                (actor.Engine == "mysql" || actor.Engine == "mariadb" || actor.Engine == "mongodb" || actor.Engine == "cassandra") &&
                // Failed collectors too: the stop seals a chain whose collector died without a final record, so its logs can be deleted.
                actor.State != "stopped" && actor.State != "removed"
            select new { actor.Engine, actor.ActorId }).ToListAsync(ct);
        foreach (var collector in collectors)
        {
            var parameters = System.Text.Json.JsonSerializer.SerializeToElement(new { collectionId = collector.ActorId });
            try
            {
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    var response = await _sender.Send(new Commands.EngineOperations.ExecuteEngineOperationCommand(
                        request.CompanyId, request.UserId, collector.Engine, "stop-log-collection", parameters), ct);
                    if (response.StatusCode != 409) break;
                    await Task.Delay(TimeSpan.FromSeconds(5), ct); // agent busy with another operation
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { }
        }
    }

    // Alerts point at the database by id only: once it is gone they can never resolve on their own.
    private async Task ResolveAlertsAsync(Guid companyId, Guid databaseId, CancellationToken ct)
    {
        var open = await _context.Alerts.Where(a => a.CompanyId == companyId && a.ResourceType == "database" &&
            a.ResourceId == databaseId && a.ResolvedAt == null).ToListAsync(ct);
        foreach (var alert in open)
        {
            alert.ResolvedAt = DateTime.UtcNow;
            alert.ResolutionReason = "Banco excluído.";
        }
    }
}
