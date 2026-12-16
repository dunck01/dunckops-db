using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;
using System.Linq;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Application.Commands.Companies;

public record RemoveMemberCommand(Guid CompanyId, Guid InviterUserId, Guid TargetUserId, string? RequestIpAddress = null, string? RequestUserAgent = null) : IRequest<bool>, IAuditableCommand
{
    public string ActionName => "member.remove";
    public string EntityType => "CompanyMember";
    public Guid? EntityId => TargetUserId;
    public string? IpAddress => RequestIpAddress;
    public string? UserAgent => RequestUserAgent;
    public object AuditMetadata => new { TargetUserId };
}

public class RemoveMemberCommandHandler : IRequestHandler<RemoveMemberCommand, bool>
{
    private readonly IApplicationDbContext _context;

    public RemoveMemberCommandHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<bool> Handle(RemoveMemberCommand request, CancellationToken cancellationToken)
    {
        var inviter = await _context.CompanyMembers.AsNoTracking()
            .FirstOrDefaultAsync(m => m.CompanyId == request.CompanyId && m.UserId == request.InviterUserId, cancellationToken);
            
        if (inviter == null || (inviter.Role != Domain.Enums.CompanyRole.Owner && inviter.Role != Domain.Enums.CompanyRole.Admin))
            throw new UnauthorizedAccessException("Apenas Owner e Admin podem remover membros.");

        if (request.InviterUserId == request.TargetUserId)
            throw new ConflictException(LocalizedText.Select("Não é permitido se auto-remover.", "You cannot remove yourself."));

        var targetMember = await _context.CompanyMembers
            .FirstOrDefaultAsync(m => m.CompanyId == request.CompanyId && m.UserId == request.TargetUserId, cancellationToken);

        if (targetMember == null)
            throw new KeyNotFoundException(LocalizedText.Select("Membro não encontrado.", "Member not found."));

        if (inviter.Role == Domain.Enums.CompanyRole.Admin && targetMember.Role is (Domain.Enums.CompanyRole.Admin or Domain.Enums.CompanyRole.Owner))
            throw new UnauthorizedAccessException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Administradores não podem remover outro administrador ou Owner.", "Administrators cannot remove another administrator or Owner."));

        if (targetMember.Role == Domain.Enums.CompanyRole.Owner)
        {
            var ownersCount = await _context.CompanyMembers.CountAsync(m => m.CompanyId == request.CompanyId && m.Role == Domain.Enums.CompanyRole.Owner, cancellationToken);
            if (ownersCount <= 1)
                throw new ConflictException(LocalizedText.Select("Não é possível remover o único Dono da companhia. Adicione outro Dono primeiro.", "You cannot remove the only Owner of the company. Add another Owner first."));
        }

        _context.CompanyMembers.Remove(targetMember);

        var existingAccess = await _context.DatabaseAccesss
            .Where(d => d.CompanyId == request.CompanyId && d.UserId == request.TargetUserId)
            .ToListAsync(cancellationToken);

        _context.DatabaseAccesss.RemoveRange(existingAccess);

        _context.AuditLogs.Add(new DunckOps.Domain.Entities.AuditLog
        {
            CompanyId = request.CompanyId,
            UserId = request.InviterUserId,
            EntityType = "CompanyMember",
            EntityId = targetMember.Id,
            Action = "member.remove",
            IpAddress = request.RequestIpAddress,
            UserAgent = request.RequestUserAgent,
            Metadata = System.Text.Json.JsonSerializer.Serialize(new { targetMember.UserId })
        });

        await _context.SaveChangesAsync(cancellationToken);
        return true;
    }
}
