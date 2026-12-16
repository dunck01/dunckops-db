using DunckOps.Application.DTOs;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries;

public sealed class GetThemeQueryHandler : IRequestHandler<GetThemeQuery, ThemeDto>
{
    private readonly IApplicationDbContext _context;

    public GetThemeQueryHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<ThemeDto> Handle(GetThemeQuery request, CancellationToken cancellationToken)
    {
        var company = await _context.Companies.FirstOrDefaultAsync(cancellationToken);
        if (company == null) return new ThemeDto(null, null);

        return new ThemeDto(company.ThemePrimaryHue, company.ThemePrimarySaturation);
    }
}
