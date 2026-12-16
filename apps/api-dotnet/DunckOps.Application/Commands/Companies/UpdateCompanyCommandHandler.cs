using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Application.Commands.Companies;

public class UpdateCompanyCommandHandler : IRequestHandler<UpdateCompanyCommand, UpdateCompanyResult>
{
    private readonly IApplicationDbContext _context;

    public UpdateCompanyCommandHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<UpdateCompanyResult> Handle(UpdateCompanyCommand request, CancellationToken cancellationToken)
    {
        var member = await _context.CompanyMembers
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.CompanyId == request.CompanyId && m.UserId == request.UserId, cancellationToken);
        if (member == null || member.Role is not (CompanyRole.Owner or CompanyRole.Admin))
            throw new ForbiddenException("Apenas Owner/Admin podem alterar configuracoes da empresa.");

        var company = await _context.Companies
            .FirstOrDefaultAsync(c => c.Id == request.CompanyId, cancellationToken);

        if (company == null)
            throw new NotFoundException(LocalizedText.Select("Empresa não encontrada.", "Company not found."), "company.not_found");

        if (request.Name != null) company.Name = request.Name;
        if (request.Slug != null) company.Slug = request.Slug;
        if (request.CoolifyUrl != null) company.CoolifyUrl = request.CoolifyUrl;

        await _context.SaveChangesAsync(cancellationToken);

        return new UpdateCompanyResult(
            company.Id,
            company.Name,
            company.Slug,
            company.IsActive ? "active" : "inactive",
            company.CoolifyUrl
        );
    }
}
