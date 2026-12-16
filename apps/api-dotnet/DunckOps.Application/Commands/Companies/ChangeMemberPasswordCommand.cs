using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Application.Commands.Companies;

public record ChangeMemberPasswordCommand(Guid CompanyId, Guid AdminUserId, Guid TargetUserId, string NewPassword, string? RequestIpAddress = null, string? RequestUserAgent = null) : IRequest<bool>, IAuditableCommand
{
    public string ActionName => "member.password.reset";
    public string EntityType => "User";
    public Guid? EntityId => TargetUserId;
    public string? IpAddress => RequestIpAddress;
    public string? UserAgent => RequestUserAgent;
    public object AuditMetadata => new { TargetUserId };
}

public class ChangeMemberPasswordCommandHandler : IRequestHandler<ChangeMemberPasswordCommand, bool>
{
    private readonly IApplicationDbContext _context;
    private readonly IPasswordHasher _passwordHasher;

    public ChangeMemberPasswordCommandHandler(IApplicationDbContext context, IPasswordHasher passwordHasher)
    {
        _context = context;
        _passwordHasher = passwordHasher;
    }

    public async Task<bool> Handle(ChangeMemberPasswordCommand request, CancellationToken cancellationToken)
    {
        // 1. Verificar autorização do AdminUserId
        var adminMember = await _context.CompanyMembers.AsNoTracking()
            .FirstOrDefaultAsync(m => m.CompanyId == request.CompanyId && m.UserId == request.AdminUserId, cancellationToken);
            
        if (adminMember == null || (adminMember.Role != Domain.Enums.CompanyRole.Owner && adminMember.Role != Domain.Enums.CompanyRole.Admin))
            throw new UnauthorizedAccessException("Apenas Owner e Admin podem redefinir senhas de membros.");

        if (request.AdminUserId == request.TargetUserId)
            throw new ConflictException(LocalizedText.Select("Não é permitido alterar a própria senha por este fluxo.", "You cannot change your own password through this flow."));

        // 2. Verificar se o TargetUserId pertence à mesma companhia
        var targetMember = await _context.CompanyMembers.AsNoTracking()
            .FirstOrDefaultAsync(m => m.CompanyId == request.CompanyId && m.UserId == request.TargetUserId, cancellationToken);

        if (targetMember == null)
            throw new KeyNotFoundException(LocalizedText.Select("Membro alvo não encontrado na companhia.", "Target member not found in the company."));

        if (adminMember.Role == Domain.Enums.CompanyRole.Admin && targetMember.Role is (Domain.Enums.CompanyRole.Admin or Domain.Enums.CompanyRole.Owner))
            throw new UnauthorizedAccessException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Administradores não podem alterar senha de outro administrador ou Owner.", "Administrators cannot change the password of another administrator or Owner."));

        // 3. Buscar e atualizar o usuário
        var user = await _context.Users.FirstOrDefaultAsync(u => u.Id == request.TargetUserId, cancellationToken);
        if (user == null)
            throw new KeyNotFoundException(LocalizedText.Select("Usuário não encontrado.", "User not found."));

        user.UpdatePassword(_passwordHasher.HashPassword(request.NewPassword));

        _context.AuditLogs.Add(new AuditLog
        {
            CompanyId = request.CompanyId,
            UserId = request.AdminUserId,
            EntityType = "User",
            EntityId = request.TargetUserId,
            Action = "member.password.reset",
            IpAddress = request.RequestIpAddress,
            UserAgent = request.RequestUserAgent,
            Metadata = System.Text.Json.JsonSerializer.Serialize(new { request.TargetUserId })
        });

        await _context.SaveChangesAsync(cancellationToken);
        return true;
    }
}
