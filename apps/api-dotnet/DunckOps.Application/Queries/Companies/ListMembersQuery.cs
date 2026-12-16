using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.Companies;

public record ListMembersQuery(Guid CompanyId, Guid UserId) : IRequest<List<MemberDto>>;

public record MemberDto(
    Guid Id,
    Guid UserId,
    string Name,
    string Email,
    string Role,
    string AccessScope,
    List<Guid> AccessibleDatabaseIds
);

public class ListMembersQueryHandler : IRequestHandler<ListMembersQuery, List<MemberDto>>
{
    private readonly IApplicationDbContext _context;

    public ListMembersQueryHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<List<MemberDto>> Handle(ListMembersQuery request, CancellationToken cancellationToken)
    {
        var actor = await _context.CompanyMembers.AsNoTracking()
            .FirstOrDefaultAsync(m => m.CompanyId == request.CompanyId && m.UserId == request.UserId, cancellationToken);

        if (actor == null || actor.Role is not (CompanyRole.Owner or CompanyRole.Admin))
            throw new UnauthorizedAccessException("Apenas Owner e Admin da empresa podem listar membros.");

        var members = await _context.CompanyMembers.AsNoTracking()
            .Include(m => m.User)
            .Where(m => m.CompanyId == request.CompanyId)
            .ToListAsync(cancellationToken);

        var userIds = members.Select(m => m.UserId).ToList();

        var dbAccess = await _context.DatabaseAccesss.AsNoTracking()
            .Where(d => d.CompanyId == request.CompanyId && userIds.Contains(d.UserId))
            .ToListAsync(cancellationToken);

        return members.Select(m => new MemberDto(
            m.Id,
            m.UserId,
            m.User?.Name ?? "Unknown",
            m.User?.Email ?? "Unknown",
            m.Role.ToString().ToLower(),
            m.AccessScope.ToString().ToLower(),
            dbAccess.Where(d => d.UserId == m.UserId).Select(d => d.DatabaseInstanceId).ToList()
        )).ToList();
    }
}
