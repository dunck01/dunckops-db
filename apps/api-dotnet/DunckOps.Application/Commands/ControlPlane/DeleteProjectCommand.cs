using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Helpers;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands.ControlPlane;

public record DeleteProjectCommand(Guid CompanyId, Guid UserId, Guid ProjectId) : IRequest<bool>;

public class DeleteProjectCommandHandler : IRequestHandler<DeleteProjectCommand, bool>
{
    private readonly IEngineDbContext _context;
    private readonly IAuthorizationService _authorizationService;

    public DeleteProjectCommandHandler(IEngineDbContext context, IAuthorizationService authorizationService)
    {
        _context = context;
        _authorizationService = authorizationService;
    }

    public async Task<bool> Handle(DeleteProjectCommand request, CancellationToken cancellationToken)
    {
        if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
        {
            throw new ForbiddenException();
        }

        var project = await _context.Projects
            .Include(p => p.StorageConfigs)
                .ThenInclude(sc => sc.AccessKeySecret)
            .Include(p => p.StorageConfigs)
                .ThenInclude(sc => sc.SecretKeySecret)
            .FirstOrDefaultAsync(p => p.Id == request.ProjectId && p.CompanyId == request.CompanyId, cancellationToken);

        if (project == null)
        {
            return false;
        }

        // Temporary helper rows (hidden provisioning/import sources) are not user databases: they never block deletion.
        var hasDatabases = await _context.DatabaseInstances
            .AsNoTracking()
            .AnyAsync(d => d.CompanyId == request.CompanyId && d.ProjectId == request.ProjectId && !d.IsTemporary, cancellationToken);

        if (hasDatabases)
        {
            throw new ConflictException(LocalizedText.Select("Exclua os bancos cadastrados neste projeto antes de excluir o projeto.",
                "Delete the databases registered in this project before deleting the project."), "project.has_databases");
        }

        var temporaries = await _context.DatabaseInstances
            .Where(d => d.CompanyId == request.CompanyId && d.ProjectId == request.ProjectId && d.IsTemporary)
            .ToListAsync(cancellationToken);
        var temporaryIds = temporaries.Select(d => d.Id).ToList();
        if (temporaryIds.Count > 0 && await _context.RestoreJobs.AsNoTracking().AnyAsync(j => j.CompanyId == request.CompanyId &&
                temporaryIds.Contains(j.SourceDatabaseId) && (j.Status == JobStatus.Pending || j.Status == JobStatus.Running), cancellationToken))
        {
            throw new ConflictException(LocalizedText.Select("Há um provisionamento em andamento neste projeto. Aguarde a conclusão antes de excluir o projeto.",
                "A provisioning is in progress in this project. Wait for it to finish before deleting the project."), "project.provisioning_in_progress");
        }

        // Engine evidence of databases already deleted from this project. Live chains, leases or unfinished operations
        // keep blocking: they must be stopped and reconciled first, never silently erased.
        var sourceIds = await _context.EngineSources.Where(s => s.CompanyId == request.CompanyId && s.ProjectId == request.ProjectId)
            .Select(s => new { s.Id, s.IsActive }).ToListAsync(cancellationToken);
        var engineSourceIds = sourceIds.Select(s => s.Id).ToList();
        if (engineSourceIds.Count > 0)
        {
            var terminal = new[] { "completed", "failed", "cancelled" };
            var actorIds = await _context.EngineActors.Where(a => a.CompanyId == request.CompanyId && engineSourceIds.Contains(a.SourceId))
                .Select(a => a.ActorId).ToListAsync(cancellationToken);
            var executionIds = await _context.EngineOperationExecutions.Where(e => e.CompanyId == request.CompanyId &&
                    (engineSourceIds.Contains(e.SourceId) || e.ProjectId == request.ProjectId))
                .Select(e => e.Id).ToListAsync(cancellationToken);
            var snapshotIds = await _context.EngineSnapshots.Where(x => x.CompanyId == request.CompanyId &&
                    (engineSourceIds.Contains(x.SourceId) || x.ProjectId == request.ProjectId))
                .Select(x => x.Id).ToListAsync(cancellationToken);
            var busy = sourceIds.Any(s => s.IsActive) ||
                await _context.EngineActors.AnyAsync(a => a.CompanyId == request.CompanyId && engineSourceIds.Contains(a.SourceId) &&
                    a.State != "stopped" && a.State != "removed" && a.State != "failed", cancellationToken) ||
                await _context.EngineArtifactLeases.AnyAsync(l => l.CompanyId == request.CompanyId && l.ReleasedAtUtc == null &&
                    ((l.ActorId != null && actorIds.Contains(l.ActorId.Value)) || (l.ExecutionId != null && executionIds.Contains(l.ExecutionId.Value)) ||
                     snapshotIds.Contains(l.SnapshotCatalogId)), cancellationToken) ||
                await _context.EngineOperationExecutions.AnyAsync(e => e.CompanyId == request.CompanyId && executionIds.Contains(e.Id) &&
                    !terminal.Contains(e.State), cancellationToken) ||
                await _context.EngineSources.AnyAsync(s => s.CompanyId == request.CompanyId && !engineSourceIds.Contains(s.Id) &&
                    s.OriginSourceId != null && engineSourceIds.Contains(s.OriginSourceId.Value), cancellationToken);
            if (busy)
            {
                throw new ConflictException(LocalizedText.Select(
                    "Há coleta ativa ou operação de proteção pendente neste projeto. Encerre as coletas e aguarde a reconciliação antes de excluir o projeto.",
                    "Collection or a protection operation is still active in this project. Stop collections and wait for reconciliation before deleting the project."),
                    "project.engine_evidence_active");
            }
        }

        // Effects only after every guard: purge evidence, helper rows and the project atomically.
        await using var transaction = _context is DbContext relational
            ? await relational.Database.BeginTransactionAsync(cancellationToken) : null;
        if (engineSourceIds.Count > 0)
        {
            await _context.EngineSources.Where(s => s.CompanyId == request.CompanyId && engineSourceIds.Contains(s.Id))
                .ExecuteUpdateAsync(x => x.SetProperty(s => s.ReservationOwnerExecutionId, (Guid?)null)
                    .SetProperty(s => s.OriginSourceId, (Guid?)null), cancellationToken);
            await _context.EngineArtifactLeases.Where(l => l.CompanyId == request.CompanyId &&
                    _context.EngineSnapshots.Any(x => x.CompanyId == request.CompanyId && x.Id == l.SnapshotCatalogId &&
                        (engineSourceIds.Contains(x.SourceId) || x.ProjectId == request.ProjectId)) ||
                    l.CompanyId == request.CompanyId && _context.EngineActors.Any(a => a.CompanyId == request.CompanyId &&
                        a.ActorId == l.ActorId && engineSourceIds.Contains(a.SourceId)) ||
                    l.CompanyId == request.CompanyId && _context.EngineOperationExecutions.Any(e => e.CompanyId == request.CompanyId &&
                        e.Id == l.ExecutionId && (engineSourceIds.Contains(e.SourceId) || e.ProjectId == request.ProjectId)))
                .ExecuteDeleteAsync(cancellationToken);
            await _context.EngineSnapshotReplicas.Where(r => r.CompanyId == request.CompanyId &&
                    _context.EngineSnapshots.Any(x => x.CompanyId == request.CompanyId && x.Id == r.SnapshotCatalogId &&
                        (engineSourceIds.Contains(x.SourceId) || x.ProjectId == request.ProjectId)))
                .ExecuteDeleteAsync(cancellationToken);
            await _context.EngineActors.Where(a => a.CompanyId == request.CompanyId && engineSourceIds.Contains(a.SourceId))
                .ExecuteDeleteAsync(cancellationToken);
            await _context.EngineSnapshots.Where(x => x.CompanyId == request.CompanyId &&
                    (engineSourceIds.Contains(x.SourceId) || x.ProjectId == request.ProjectId))
                .ExecuteDeleteAsync(cancellationToken);
            await _context.EngineOperationExecutions.Where(e => e.CompanyId == request.CompanyId &&
                    (engineSourceIds.Contains(e.SourceId) || e.ProjectId == request.ProjectId))
                .ExecuteDeleteAsync(cancellationToken);
            await _context.EngineSources.Where(s => s.CompanyId == request.CompanyId && engineSourceIds.Contains(s.Id))
                .ExecuteDeleteAsync(cancellationToken);
        }

        foreach (var temporary in temporaries)
        {
            // Helper credentials are named after the temporary row; the backup encryption key may be shared with the real database.
            var helperSecrets = await _context.Secrets
                .Where(s => s.CompanyId == request.CompanyId && (s.Id == temporary.ConnectionSecretId ||
                    s.Name == $"database-{temporary.Name}-target-credentials"))
                .ToListAsync(cancellationToken);
            _context.DatabaseInstances.Remove(temporary);
            _context.Secrets.RemoveRange(helperSecrets);
        }

        var auditLogs = await _context.AuditLogs
            .Where(a => a.CompanyId == request.CompanyId && a.ProjectId == request.ProjectId)
            .ToListAsync(cancellationToken);

        foreach (var auditLog in auditLogs)
        {
            auditLog.ProjectId = null;
        }

        var backupPolicies = await _context.BackupPolicys
            .Where(p => p.CompanyId == request.CompanyId && p.ProjectId == request.ProjectId)
            .ToListAsync(cancellationToken);

        foreach (var backupPolicy in backupPolicies)
        {
            backupPolicy.ProjectId = null;
        }

        foreach (var storageConfig in project.StorageConfigs.ToList())
        {
            if (storageConfig.AccessKeySecret != null)
            {
                _context.Secrets.Remove(storageConfig.AccessKeySecret);
            }

            if (storageConfig.SecretKeySecret != null)
            {
                _context.Secrets.Remove(storageConfig.SecretKeySecret);
            }

            _context.StorageConfigs.Remove(storageConfig);
        }

        _context.Projects.Remove(project);
        _context.AuditLogs.Add(new AuditLog
        {
            CompanyId = request.CompanyId,
            UserId = request.UserId,
            Action = "project_deleted",
            EntityType = "Project",
            EntityId = project.Id,
            Metadata = $"{{\"name\":\"{project.Name}\",\"slug\":\"{project.Slug}\"}}"
        });

        await _context.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);

        return true;
    }
}
