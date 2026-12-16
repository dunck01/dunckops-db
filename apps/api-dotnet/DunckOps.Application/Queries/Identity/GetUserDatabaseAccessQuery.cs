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

public record GetUserDatabaseAccessQuery(Guid CompanyId, Guid ActorUserId, Guid UserId, int PageNumber = 1, int PageSize = 10) : IRequest<PagedResult<DatabaseAccessDto>>;

public record DatabaseAccessDto(
    Guid DatabaseInstanceId,
    string DatabaseName,
    Guid ProjectId,
    string[] Permissions
);

public class GetUserDatabaseAccessQueryHandler : IRequestHandler<GetUserDatabaseAccessQuery, PagedResult<DatabaseAccessDto>>
{
    private readonly IApplicationDbContext _context;

    public GetUserDatabaseAccessQueryHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<PagedResult<DatabaseAccessDto>> Handle(GetUserDatabaseAccessQuery request, CancellationToken cancellationToken)
    {
        var actor = await _context.CompanyMembers
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.CompanyId == request.CompanyId && m.UserId == request.ActorUserId, cancellationToken);

        if (actor == null ||
            (request.ActorUserId != request.UserId && actor.Role is not (CompanyRole.Owner or CompanyRole.Admin)))
        {
            throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Apenas o próprio usuário ou Owner/Admin pode consultar grants.", "Only the user or an Owner/Admin can view grants."));
        }

        var member = await _context.CompanyMembers
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.CompanyId == request.CompanyId && m.UserId == request.UserId, cancellationToken);

        if (member == null)
        {
            throw new NotFoundException("User not found in company");
        }

        if (actor.Role == CompanyRole.Admin &&
            request.ActorUserId != request.UserId &&
            member.Role is (CompanyRole.Admin or CompanyRole.Owner))
        {
            throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Admin não pode consultar grants de outro administrador ou Owner.", "Admin cannot view grants of another administrator or Owner."));
        }

        var query = _context.DatabaseAccesss
            .AsNoTracking()
            .Include(da => da.DatabaseInstance)
            .Where(da => da.CompanyId == request.CompanyId && da.UserId == request.UserId);

        var totalCount = await query.CountAsync(cancellationToken);

        var access = await query
            .OrderBy(da => da.CreatedAt)
            .Skip((request.PageNumber - 1) * request.PageSize)
            .Take(request.PageSize)
            .Select(da => new 
            {
                da.DatabaseInstanceId,
                DatabaseInstanceName = da.DatabaseInstance.Name,
                da.DatabaseInstance.ProjectId,
                da.Permissions
            })
            .ToListAsync(cancellationToken);

        var items = access.Select(da => new DatabaseAccessDto(
            da.DatabaseInstanceId,
            da.DatabaseInstanceName,
            da.ProjectId,
            DeserializePermissions(da.Permissions)
        )).ToList();

        return new PagedResult<DatabaseAccessDto>(items, totalCount, request.PageNumber, request.PageSize);
    }

    private static string[] DeserializePermissions(string? permissions)
    {
        if (string.IsNullOrWhiteSpace(permissions)) return System.Array.Empty<string>();

        try
        {
            var parsed = System.Text.Json.JsonSerializer.Deserialize<string[]>(permissions);
            return parsed?.Select(NormalizePermission).Where(permission => permission != null).Select(permission => permission!).Distinct().ToArray()
                ?? System.Array.Empty<string>();
        }
        catch (System.Text.Json.JsonException)
        {
            var legacyPermission = NormalizePermission(permissions);
            return legacyPermission == null ? System.Array.Empty<string>() : new[] { legacyPermission };
        }
    }

    private static string? NormalizePermission(string? permission) => permission?.Trim().ToLowerInvariant() switch
    {
        "view" or "database:view" => "database:view",
        "test_connection" => "test_connection",
        "view_backups" or "backup:view" => "backup:view",
        "backup" or "run_backup" or "backup:trigger" => "backup:trigger",
        "view_pitr" or "pitr:view" => "pitr:view",
        "restore" or "run_restore" or "pitr:restore" => "pitr:restore",
        "view_audit_logs" or "audit:view" => "audit:view",
        "query" or "run_query" or "data:read" => "data:read",
        "data:write" => "data:write",
        "data:schema" => "data:schema",
        "standby:manage" => "standby:manage",
        "standby:promote" => "standby:promote",
        "manage" => "manage",
        _ => null
    };
}
