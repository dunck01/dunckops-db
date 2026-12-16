using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Application.Queries.ControlPlane;

public record PitrGapDto(
    Guid Id,
    DateTime StartAt,
    DateTime EndAt,
    string Reason
);

public record GetDunckOpsGapsQuery(Guid CompanyId, Guid UserId, Guid DatabaseId) : IRequest<List<PitrGapDto>>;

public class GetDunckOpsGapsQueryHandler : IRequestHandler<GetDunckOpsGapsQuery, List<PitrGapDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly IAuthorizationService _authorizationService;

    public GetDunckOpsGapsQueryHandler(IApplicationDbContext context, IAuthorizationService authorizationService)
    {
        _context = context;
        _authorizationService = authorizationService;
    }

    public async Task<List<PitrGapDto>> Handle(GetDunckOpsGapsQuery request, CancellationToken cancellationToken)
    {
        // Validar permissão do usuário para ver a base de dados
        var database = await _authorizationService.AssertDatabasePermissionAsync(
            request.CompanyId,
            request.UserId,
            request.DatabaseId,
            "view",
            cancellationToken);

        if (database == null)
        {
            throw new UnauthorizedAccessException(LocalizedText.Select("Você não tem acesso a esta base de dados.", "You do not have access to this database."));
        }

        var gaps = await _context.PitrGaps
            .AsNoTracking()
            .Where(g => g.DatabaseInstanceId == request.DatabaseId && g.CompanyId == request.CompanyId)
            .OrderBy(g => g.StartAt)
            .Select(g => new PitrGapDto(
                g.Id,
                g.StartAt,
                g.EndAt,
                g.Reason
            ))
            .ToListAsync(cancellationToken);

        return gaps;
    }
}
