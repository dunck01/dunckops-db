using DunckOps.Application.Commands;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Commands;

public sealed class UpdateThemeCommandHandler : IRequestHandler<UpdateThemeCommand>
{
    private readonly IApplicationDbContext _context;

    public UpdateThemeCommandHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task Handle(UpdateThemeCommand request, CancellationToken cancellationToken)
    {
        var company = await _context.Companies.FirstOrDefaultAsync(cancellationToken);
        if (company == null) return;

        company.ThemePrimaryHue = request.Hue;
        company.ThemePrimarySaturation = request.Saturation;

        await _context.SaveChangesAsync(cancellationToken);
    }
}
