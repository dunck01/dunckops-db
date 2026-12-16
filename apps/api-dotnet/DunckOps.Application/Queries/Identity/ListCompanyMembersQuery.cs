using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Models;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.Identity;

public record ListCompanyMembersQuery(Guid CompanyId, Guid ActorUserId, int PageNumber = 1, int PageSize = 10) : IRequest<PagedResult<CompanyMemberDto>>;

public record CompanyMemberDto(
    Guid Id,
    string Role,
    string AccessScope,
    System.DateTime CreatedAt,
    System.DateTime? UpdatedAt,
    UserSummaryDto User,
    int DatabaseAccessCount
);

public record UserSummaryDto(
    Guid Id,
    string Name,
    string Email,
    string Status,
    System.DateTime CreatedAt,
    System.DateTime? UpdatedAt
);

public class ListCompanyMembersQueryHandler : IRequestHandler<ListCompanyMembersQuery, PagedResult<CompanyMemberDto>>
{
    private readonly IApplicationDbContext _context;

    public ListCompanyMembersQueryHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<PagedResult<CompanyMemberDto>> Handle(ListCompanyMembersQuery request, CancellationToken cancellationToken)
    {
        var actor = await _context.CompanyMembers
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.CompanyId == request.CompanyId && m.UserId == request.ActorUserId, cancellationToken);

        if (actor == null || actor.Role is not (CompanyRole.Owner or CompanyRole.Admin))
        {
            throw new ForbiddenException("Apenas Owner ou Admin da empresa pode listar membros.");
        }

        var query = _context.CompanyMembers
            .AsNoTracking()
            .Where(m => m.CompanyId == request.CompanyId);

        var totalCount = await query.CountAsync(cancellationToken);

        var members = await query
            .OrderBy(m => m.CreatedAt)
            .Skip((request.PageNumber - 1) * request.PageSize)
            .Take(request.PageSize)
            .Select(m => new CompanyMemberDto(
                m.Id,
                m.Role.ToString(),
                m.AccessScope.ToString(),
                m.CreatedAt,
                m.UpdatedAt,
                new UserSummaryDto(
                    m.User.Id,
                    m.User.Name,
                    m.User.Email,
                    m.User.Status.ToString(),
                    m.User.CreatedAt,
                    m.User.UpdatedAt
                ),
                _context.DatabaseAccesss.Count(da => da.UserId == m.UserId && da.CompanyId == m.CompanyId)
            ))
            .ToListAsync(cancellationToken);

        return new PagedResult<CompanyMemberDto>(members, totalCount, request.PageNumber, request.PageSize);
    }
}
