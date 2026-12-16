using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Common.Models;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.Admin;

public record ListCompaniesAdminQuery(int PageNumber = 1, int PageSize = 10) : IRequest<PagedResult<AdminCompanyDto>>;

public record AdminCompanyDto(Guid Id, string Name, string Slug, string Status, DateTime CreatedAt, int UsersCount, int DatabasesCount);

public class ListCompaniesAdminQueryHandler : IRequestHandler<ListCompaniesAdminQuery, PagedResult<AdminCompanyDto>>
{
    private readonly IApplicationDbContext _context;

    public ListCompaniesAdminQueryHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<PagedResult<AdminCompanyDto>> Handle(ListCompaniesAdminQuery request, CancellationToken cancellationToken)
    {
        var query = _context.Companies
            .AsNoTracking()
            .Include(c => c.Members)
            .Include(c => c.Databases);

        var totalCount = await query.CountAsync(cancellationToken);

        var companies = await query
            .OrderByDescending(c => c.CreatedAt)
            .Skip((request.PageNumber - 1) * request.PageSize)
            .Take(request.PageSize)
            .Select(c => new AdminCompanyDto(
                c.Id,
                c.Name,
                c.Slug,
                c.IsActive ? "Active" : "Inactive",
                c.CreatedAt,
                c.Members.Count,
                c.Databases.Count
            ))
            .ToListAsync(cancellationToken);

        return new PagedResult<AdminCompanyDto>(companies, totalCount, request.PageNumber, request.PageSize);
    }
}
