using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Domain.Exceptions;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

public record DeleteStorageConfigCommand(Guid CompanyId, Guid UserId, Guid StorageConfigId) : IRequest<bool>;

public class DeleteStorageConfigCommandHandler : IRequestHandler<DeleteStorageConfigCommand, bool>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;

    public DeleteStorageConfigCommandHandler(IApplicationDbContext context, IAuthorizationService authorizationService)
    {
        _context = context;
        _authorizationService = authorizationService;
    }

    public async Task<bool> Handle(DeleteStorageConfigCommand request, CancellationToken cancellationToken)
    {
        if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
        {
            throw new ForbiddenException();
        }

        var config = await _context.StorageConfigs
            .Include(sc => sc.AccessKeySecret)
            .Include(sc => sc.SecretKeySecret)
            .FirstOrDefaultAsync(sc => sc.Id == request.StorageConfigId && sc.CompanyId == request.CompanyId, cancellationToken);

        if (config == null)
        {
            return false;
        }

        var replicatedFrom = await _context.StorageConfigs.AsNoTracking()
            .Where(sc => sc.CompanyId == request.CompanyId && sc.ReplicationStorageConfigId == config.Id)
            .Select(sc => sc.Name).FirstOrDefaultAsync(cancellationToken);
        if (replicatedFrom != null)
            throw new BusinessException(LocalizedText.Select(
                $"Este storage é o destino de replicação de \"{replicatedFrom}\". Remova a replicação nesse storage antes de excluir.",
                $"This storage is the replication target of \"{replicatedFrom}\". Remove the replication on that storage before deleting it."),
                "storage.replication_target_in_use");

        var activeDatabaseName = await _context.DatabaseInstances.AsNoTracking()
            .Where(db => db.CompanyId == request.CompanyId && db.StorageConfigId == config.Id)
            .Select(db => db.Name)
            .FirstOrDefaultAsync(cancellationToken);
        if (activeDatabaseName != null)
            throw new ConflictException(LocalizedText.Select(
                $"Este storage está em uso pelo banco \"{activeDatabaseName}\". Altere o storage ou exclua os bancos vinculados antes de remover este destino.",
                $"This storage is in use by database \"{activeDatabaseName}\". Change the storage or delete the linked databases before removing this destination."),
                "storage.in_use");

        if (_context is IEngineDbContext engineContext)
        {
            var activeSourceName = await engineContext.EngineSources.AsNoTracking()
                .Where(s => s.CompanyId == request.CompanyId && s.StorageConfigId == config.Id &&
                    (s.DatabaseInstanceId != null || s.IsActive))
                .Select(s => s.Name)
                .FirstOrDefaultAsync(cancellationToken);
            if (activeSourceName != null)
                throw new ConflictException(LocalizedText.Select(
                    $"Este storage ainda está referenciado por uma fonte ativa (\"{activeSourceName}\"). Conclua ou exclua essa fonte antes de remover o storage.",
                    $"This storage is still referenced by an active source (\"{activeSourceName}\"). Finish or delete that source before removing the storage."),
                    "storage.in_use");

            var hasActiveExecution = await engineContext.EngineOperationExecutions.AsNoTracking()
                .AnyAsync(e => e.CompanyId == request.CompanyId && e.StorageConfigId == config.Id &&
                    e.State != "completed" && e.State != "failed" && e.State != "cancelled", cancellationToken);
            if (hasActiveExecution)
                throw new ConflictException(LocalizedText.Select(
                    "Há uma operação pendente ou em andamento usando este storage. Aguarde a conclusão ou reconciliação antes de excluir.",
                    "There is an active or pending operation using this storage. Wait for completion or reconciliation before deleting it."),
                    "storage.operation_in_progress");

            var activeReplicaSourceIds = engineContext.EngineSources.AsNoTracking()
                .Where(s => s.CompanyId == request.CompanyId && (s.DatabaseInstanceId != null || s.IsActive))
                .Select(s => s.Id);
            var hasActiveReplica = await engineContext.EngineSnapshotReplicas.AsNoTracking()
                .AnyAsync(r => r.CompanyId == request.CompanyId && r.StorageConfigId == config.Id &&
                    engineContext.EngineSnapshots.Any(s => s.CompanyId == request.CompanyId && s.Id == r.SnapshotCatalogId && activeReplicaSourceIds.Contains(s.SourceId)),
                    cancellationToken);
            if (hasActiveReplica)
                throw new ConflictException(LocalizedText.Select(
                    "Este storage guarda réplicas de snapshots de bancos ativos. Exclua ou expire essas réplicas antes de remover o storage.",
                    "This storage holds snapshot replicas for active databases. Delete or expire those replicas before removing the storage."),
                    "storage.replicas_in_use");

            var inactiveSources = await engineContext.EngineSources
                .Where(s => s.CompanyId == request.CompanyId && s.StorageConfigId == config.Id &&
                    s.DatabaseInstanceId == null && !s.IsActive)
                .ToListAsync(cancellationToken);
            foreach (var source in inactiveSources)
                source.StorageConfigId = null;

            var terminalExecutions = await engineContext.EngineOperationExecutions
                .Where(e => e.CompanyId == request.CompanyId && e.StorageConfigId == config.Id &&
                    (e.State == "completed" || e.State == "failed" || e.State == "cancelled"))
                .ToListAsync(cancellationToken);
            foreach (var execution in terminalExecutions)
                execution.StorageConfigId = null;

            var orphanReplicas = await engineContext.EngineSnapshotReplicas
                .Where(r => r.CompanyId == request.CompanyId && r.StorageConfigId == config.Id)
                .ToListAsync(cancellationToken);
            if (orphanReplicas.Count > 0)
                engineContext.EngineSnapshotReplicas.RemoveRange(orphanReplicas);
        }

        if (config.AccessKeySecret != null)
        {
            _context.Secrets.Remove(config.AccessKeySecret);
        }

        if (config.SecretKeySecret != null)
        {
            _context.Secrets.Remove(config.SecretKeySecret);
        }

        _context.StorageConfigs.Remove(config);
        await _context.SaveChangesAsync(cancellationToken);

        return true;
    }
}
