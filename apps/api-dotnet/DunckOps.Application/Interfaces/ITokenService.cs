namespace DunckOps.Application.Interfaces;

public interface ITokenService
{
    string GenerateAccessToken(Guid userId, Guid companyId, Guid memberId, Guid sessionId, DunckOps.Domain.Enums.SystemRole systemRole);
    string GenerateMfaToken(Guid userId);
    string GenerateRefreshToken();
}
