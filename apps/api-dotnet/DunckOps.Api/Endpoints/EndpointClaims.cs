using DunckOps.Application.Common.Exceptions;

namespace DunckOps.Api.Endpoints;

public static class EndpointClaims
{
    public static Guid GetCompanyId(HttpContext context) =>
        GetRequiredGuidClaim(context, "companyId");

    public static Guid GetUserId(HttpContext context) =>
        GetRequiredGuidClaim(context, "userId", "id");

    private static Guid GetRequiredGuidClaim(HttpContext context, params string[] claimTypes)
    {
        var value = context.User.Claims.FirstOrDefault(c => claimTypes.Contains(c.Type))?.Value;

        if (!Guid.TryParse(value, out var id))
        {
            throw new UnauthorizedException("Sessão inválida ou expirada.", "auth.session_invalid");
        }

        return id;
    }
}
