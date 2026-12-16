using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Application.Commands.Backups;

public record DeleteBackupCommand(Guid CompanyId, Guid UserId, Guid BackupId) : IRequest<bool>;

public class DeleteBackupCommandHandler : IRequestHandler<DeleteBackupCommand, bool>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;

    public DeleteBackupCommandHandler(IApplicationDbContext context, IAuthorizationService authorizationService)
    {
        _context = context;
        _authorizationService = authorizationService;
    }

    public async Task<bool> Handle(DeleteBackupCommand request, CancellationToken cancellationToken)
    {
        if (!await _authorizationService.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
        {
            throw new ForbiddenException("Forbidden");
        }

        var backup = await _context.Backups
            .Include(b => b.Artifacts)
            .FirstOrDefaultAsync(b => b.Id == request.BackupId && b.CompanyId == request.CompanyId, cancellationToken);

        if (backup == null) return false;

        if (backup.Status is JobStatus.Pending or JobStatus.Running)
        {
            throw new BusinessException("Não é possível excluir um backup em andamento.", "backup.delete_in_progress");
        }

        var referenced = await _context.RestoreJobs.AnyAsync(
            j => j.SourceBackupId == backup.Id &&
                 (j.Status == JobStatus.Pending || j.Status == JobStatus.Running),
            cancellationToken);
        if (referenced)
        {
            throw new BusinessException("Este backup está em uso por um restore em andamento.", "backup.delete_in_use");
        }

        if (backup.Status == JobStatus.Completed && backup.Type == BackupType.Full)
        {
            var newerFullExists = await _context.Backups.AnyAsync(
                b => b.DatabaseInstanceId == backup.DatabaseInstanceId &&
                     b.Type == BackupType.Full &&
                     b.Status == JobStatus.Completed &&
                     (b.CompletedAt ?? b.CreatedAt) > (backup.CompletedAt ?? backup.CreatedAt),
                cancellationToken);
            if (!newerFullExists)
            {
                throw new BusinessException(
                    LocalizedText.Select("Não é possível excluir o backup completo mais recente enquanto ele for a base da cadeia PITR. Aguarde um novo full ou a retenção automática.", "The most recent full backup cannot be deleted while it is the base of the PITR chain. Wait for a new full backup or automatic retention."),
                    "backup.delete_latest_full");
            }
        }

        if (backup.Artifacts.Count > 0)
        {
            _context.BackupArtifacts.RemoveRange(backup.Artifacts);
        }

        _context.Backups.Remove(backup);
        await _context.SaveChangesAsync(cancellationToken);

        return true;
    }
}
