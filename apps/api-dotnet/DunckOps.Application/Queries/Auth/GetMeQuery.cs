using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Commands.Auth;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.Auth;

public record GetMeQuery(Guid UserId, Guid CompanyId, Guid MemberId) : IRequest<GetMeResponse>;

public record GetMeResponse(UserDto User, CompanyDto Company, MemberDto Member, string AuthType);

public class GetMeQueryHandler : IRequestHandler<GetMeQuery, GetMeResponse>
{
    private readonly IApplicationDbContext _context;

    public GetMeQueryHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<GetMeResponse> Handle(GetMeQuery request, CancellationToken cancellationToken)
    {
        var user = await _context.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == request.UserId, cancellationToken);
            
        var company = await _context.Companies
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == request.CompanyId, cancellationToken);
            
        var member = await _context.CompanyMembers
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.Id == request.MemberId, cancellationToken);

        if (user == null || company == null || member == null)
            throw new UnauthorizedAccessException("User or company not found.");

        var userDto = new UserDto(user.Id, user.Name, user.Email, user.IsActive ? "active" : "inactive");
        var companyDto = new CompanyDto(company.Id, company.Name, company.Slug, company.IsActive ? "active" : "inactive");
        
        string roleStr = member.Role switch
        {
            CompanyRole.Owner => "owner",
            CompanyRole.Admin => "admin",
            CompanyRole.User => "user",
            _ => "user"
        };
        
        var accessScope = member.AccessScope == AccessScope.AllDatabases ? "all_databases" : "selected_databases";
        var memberDto = new MemberDto(member.Id, member.CompanyId, member.UserId, roleStr, accessScope);
        
        var authType = user.SystemRole == SystemRole.SystemAdmin ? "admin" : "user";

        return new GetMeResponse(userDto, companyDto, memberDto, authType);
    }
}
