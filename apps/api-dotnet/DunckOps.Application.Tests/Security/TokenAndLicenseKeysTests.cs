using System.IdentityModel.Tokens.Jwt;
using DunckOps.Domain.Enums;
using DunckOps.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace DunckOps.Application.Tests.Security;

public class TokenServiceTests
{
    private static TokenService CreateService(string? key = null)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Key"] = key ?? "this-is-a-very-long-secret-key-for-testing-purposes-that-is-at-least-32-bytes",
                ["Jwt:Issuer"] = "test-issuer",
                ["Jwt:Audience"] = "test-audience"
            })
            .Build();
        return new TokenService(config);
    }

    [Fact]
    public void GenerateAccessToken_ContainsRequiredClaims()
    {
        var service = CreateService();
        var userId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var memberId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();

        var token = service.GenerateAccessToken(userId, companyId, memberId, sessionId, SystemRole.Customer);
        var handler = new JwtSecurityTokenHandler();
        var jwt = handler.ReadJwtToken(token);

        jwt.Claims.Should().Contain(c => c.Type == "sub" && c.Value == userId.ToString());
        jwt.Claims.Should().Contain(c => c.Type == "userId" && c.Value == userId.ToString());
        jwt.Claims.Should().Contain(c => c.Type == "companyId" && c.Value == companyId.ToString());
        jwt.Claims.Should().Contain(c => c.Type == "memberId" && c.Value == memberId.ToString());
        jwt.Claims.Should().Contain(c => c.Type == "sessionId" && c.Value == sessionId.ToString());
        jwt.Claims.Should().Contain(c => c.Type == "systemRole" && c.Value == "Customer");
        jwt.Claims.Should().Contain(c => c.Type == "iat");
        jwt.Claims.Should().Contain(c => c.Type == "jti");
    }

    [Fact]
    public void GenerateAccessToken_ContainsIat()
    {
        var service = CreateService();
        var token = service.GenerateAccessToken(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), SystemRole.Customer);
        var handler = new JwtSecurityTokenHandler();
        var jwt = handler.ReadJwtToken(token);

        var iatClaim = jwt.Claims.FirstOrDefault(c => c.Type == "iat");
        iatClaim.Should().NotBeNull();
        iatClaim!.Value.Should().NotBeNullOrEmpty();
        long.Parse(iatClaim.Value).Should().BeGreaterThan(0);
    }

    [Fact]
    public void GenerateMfaToken_ContainsMfaPending()
    {
        var service = CreateService();
        var userId = Guid.NewGuid();

        var token = service.GenerateMfaToken(userId);
        var handler = new JwtSecurityTokenHandler();
        var jwt = handler.ReadJwtToken(token);

        jwt.Claims.Should().Contain(c => c.Type == "mfa_pending" && c.Value == "true");
        jwt.Claims.Should().Contain(c => c.Type == "userId" && c.Value == userId.ToString());
        jwt.Claims.Should().Contain(c => c.Type == "iat");
    }

    [Fact]
    public void GenerateMfaToken_DoesNotContainCompanyIdOrSessionId()
    {
        var service = CreateService();
        var token = service.GenerateMfaToken(Guid.NewGuid());
        var handler = new JwtSecurityTokenHandler();
        var jwt = handler.ReadJwtToken(token);

        jwt.Claims.Should().NotContain(c => c.Type == "companyId");
        jwt.Claims.Should().NotContain(c => c.Type == "sessionId");
        jwt.Claims.Should().NotContain(c => c.Type == "memberId");
    }

    [Fact]
    public void GenerateRefreshToken_ReturnsBase64String()
    {
        var service = CreateService();
        var token = service.GenerateRefreshToken();

        token.Should().NotBeNullOrEmpty();
        var bytes = Convert.FromBase64String(token);
        bytes.Length.Should().Be(32);
    }

    [Fact]
    public void GenerateRefreshToken_ReturnsDifferentTokensEachCall()
    {
        var service = CreateService();
        var token1 = service.GenerateRefreshToken();
        var token2 = service.GenerateRefreshToken();

        token1.Should().NotBe(token2);
    }
}