using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Application.Commands.Identity;

public record UpdateCompanyMemberCommand(
    Guid CompanyId,
    Guid ActorUserId,
    Guid MemberId,
    string? Name,
    string? Role,
    string? AccessScope,
    string? Status,
    string? RequestIpAddress = null,
    string? RequestUserAgent = null
) : IRequest<bool>, IAuditableCommand
{
    public string ActionName => "member.update";
    public string EntityType => "CompanyMember";
    public Guid? EntityId => MemberId;
    public string? IpAddress => RequestIpAddress;
    public string? UserAgent => RequestUserAgent;
    public object AuditMetadata => new
    {
        MemberId,
        Role,
        AccessScope,
        Status,
        NameChanged = !string.IsNullOrWhiteSpace(Name)
    };
}

public class UpdateCompanyMemberCommandHandler : IRequestHandler<UpdateCompanyMemberCommand, bool>
{
    private readonly IApplicationDbContext _context;

    public UpdateCompanyMemberCommandHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<bool> Handle(UpdateCompanyMemberCommand request, CancellationToken cancellationToken)
    {
        var actor = await _context.CompanyMembers
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.CompanyId == request.CompanyId && m.UserId == request.ActorUserId, cancellationToken);

        if (actor == null || actor.Role is not (CompanyRole.Owner or CompanyRole.Admin))
        {
            throw new ForbiddenException("Apenas Owner ou Admin da empresa pode atualizar membros.");
        }

        var member = await _context.CompanyMembers
            .Include(m => m.User)
            .FirstOrDefaultAsync(m => m.Id == request.MemberId && m.CompanyId == request.CompanyId, cancellationToken);

        if (member == null)
        {
            throw new NotFoundException("Member not found");
        }

        if (actor.Role == CompanyRole.Admin && member.Role is (CompanyRole.Admin or CompanyRole.Owner))
        {
            throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Admin não pode alterar outro administrador ou Owner.", "Admin cannot change another administrator or Owner."));
        }

        CompanyRole? requestedRole = null;
        if (request.Role != null)
        {
            if (!TryParseRole(request.Role, out var role))
            {
                throw new BusinessException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Perfil de membro inválido.", "Invalid member profile."));
            }

            requestedRole = role;
            if (actor.Role == CompanyRole.Admin && role is (CompanyRole.Admin or CompanyRole.Owner) && role != member.Role)
            {
                throw new ForbiddenException("Somente Owner pode promover membro a administrador.");
            }

            if (request.ActorUserId == member.UserId && role != member.Role)
            {
                throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Não é permitido alterar o próprio papel.", "Changing your own role is not allowed."));
            }
        }

        AccessScope? requestedAccessScope = null;
        if (request.AccessScope != null)
        {
            if (!TryParseAccessScope(request.AccessScope, out var accessScope))
            {
                throw new BusinessException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Escopo de acesso inválido.", "Invalid access scope."));
            }

            requestedAccessScope = accessScope;
        }

        var previousRole = member.Role;
        var effectiveRole = requestedRole ?? previousRole;
        var effectiveScope = requestedAccessScope ?? (requestedRole.HasValue
            ? effectiveRole == CompanyRole.User ? AccessScope.SelectedDatabases : AccessScope.AllDatabases
            : member.AccessScope);
        if (effectiveRole == CompanyRole.User && effectiveScope != AccessScope.SelectedDatabases)
        {
            throw new BusinessException(LocalizedText.Select("Usuários padrão devem receber acesso por banco selecionado.", "Standard users must be granted access per selected database."));
        }
        if (effectiveRole is CompanyRole.Admin or CompanyRole.Owner && effectiveScope != AccessScope.AllDatabases)
        {
            throw new BusinessException("Owner e Admin possuem acesso global.");
        }

        UserStatus? requestedStatus = null;
        if (request.Status != null)
        {
            requestedStatus = request.Status.Trim().ToLowerInvariant() switch
            {
                "active" => UserStatus.Active,
                "inactive" or "disabled" => UserStatus.Disabled,
                _ => throw new BusinessException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Status de membro inválido.", "Invalid member status."))
            };
        }

        if (member.Role == CompanyRole.Owner &&
            ((requestedRole.HasValue && requestedRole.Value != CompanyRole.Owner) ||
             (requestedStatus.HasValue && requestedStatus.Value != UserStatus.Active)))
        {
            var ownersCount = await _context.CompanyMembers
                .CountAsync(m => m.CompanyId == request.CompanyId && m.Role == CompanyRole.Owner, cancellationToken);
            if (ownersCount <= 1)
            {
                throw new BusinessException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Não é possível rebaixar ou desativar o último Owner da empresa.", "Cannot demote or deactivate the company's last Owner."));
            }
        }

        if (!string.IsNullOrEmpty(request.Name))
        {
            member.User.UpdateName(request.Name);
        }

        if (requestedStatus.HasValue)
        {
            member.User.UpdateStatus(requestedStatus.Value);
        }

        if (requestedRole.HasValue)
        {
            member.Role = requestedRole.Value;
            member.MarkAsUpdated();
        }

        if (requestedAccessScope.HasValue || requestedRole.HasValue)
        {
            member.AccessScope = effectiveScope;
            member.MarkAsUpdated();
        }

        if (previousRole == CompanyRole.User && effectiveRole is (CompanyRole.Admin or CompanyRole.Owner))
        {
            var grants = await _context.DatabaseAccesss
                .Where(access => access.CompanyId == request.CompanyId && access.UserId == member.UserId)
                .ToListAsync(cancellationToken);
            _context.DatabaseAccesss.RemoveRange(grants);
        }

        _context.AuditLogs.Add(new DunckOps.Domain.Entities.AuditLog
        {
            CompanyId = request.CompanyId,
            UserId = request.ActorUserId,
            EntityType = "CompanyMember",
            EntityId = member.Id,
            Action = "member.update",
            IpAddress = request.RequestIpAddress,
            UserAgent = request.RequestUserAgent,
            Metadata = System.Text.Json.JsonSerializer.Serialize(new
            {
                TargetUserId = member.UserId,
                Role = member.Role.ToString(),
                AccessScope = member.AccessScope.ToString(),
                Status = request.Status,
                NameChanged = !string.IsNullOrWhiteSpace(request.Name)
            })
        });

        await _context.SaveChangesAsync(cancellationToken);
        return true;
    }

    private static bool TryParseRole(string value, out CompanyRole role)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "owner":
                role = CompanyRole.Owner;
                return true;
            case "admin":
                role = CompanyRole.Admin;
                return true;
            case "user":
                role = CompanyRole.User;
                return true;
            default:
                role = default;
                return false;
        }
    }

    private static bool TryParseAccessScope(string value, out AccessScope accessScope)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "all":
            case "alldatabases":
                accessScope = AccessScope.AllDatabases;
                return true;
            case "custom":
            case "selecteddatabases":
                accessScope = AccessScope.SelectedDatabases;
                return true;
            default:
                accessScope = default;
                return false;
        }
    }

}
