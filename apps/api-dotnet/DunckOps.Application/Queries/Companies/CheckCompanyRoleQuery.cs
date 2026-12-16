using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.Companies;

public record CheckCompanyRoleQuery(Guid CompanyId, Guid UserId) : IRequest<string>;

public class CheckCompanyRoleQueryHandler : IRequestHandler<CheckCompanyRoleQuery, string>
{
    private readonly IApplicationDbContext _context;

    public CheckCompanyRoleQueryHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<string> Handle(CheckCompanyRoleQuery request, CancellationToken cancellationToken)
    {
        var member = await _context.CompanyMembers
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.CompanyId == request.CompanyId && m.UserId == request.UserId, cancellationToken);

        if (member == null)
            throw new ForbiddenException("Usuário não pertence a esta empresa.", "company.not_member");

        return member.Role.ToString().ToLower();
    }
}
