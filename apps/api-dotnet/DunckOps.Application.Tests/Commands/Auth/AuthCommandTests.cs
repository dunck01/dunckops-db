using DunckOps.Application.Commands.Auth;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Domain.Enums;
using DunckOps.Domain.Exceptions;
using DunckOps.Infrastructure.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace DunckOps.Application.Tests.Commands.Auth;

public class RegisterCommandHandlerTests
{
    private ApplicationDbContext CreateContext() => TestDbFactory.Create();

    private (IPasswordHasher hasher, ITokenService tokenService) CreateMocks()
    {
        var hasher = Substitute.For<IPasswordHasher>();
        hasher.HashPassword(Arg.Any<string>()).Returns("$2a$11$hashedpassword");
        var tokenService = Substitute.For<ITokenService>();
        tokenService.GenerateRefreshToken().Returns("refresh-token-123");
        tokenService.GenerateAccessToken(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<SystemRole>())
            .Returns("access-token-123");
        return (hasher, tokenService);
    }

    [Fact]
    public async Task Handle_ValidRequest_CreatesCompanyUserMemberAndSession()
    {
        using var context = CreateContext();
        var (hasher, tokenService) = CreateMocks();
        var handler = new RegisterCommandHandler(context, hasher, tokenService);

        var command = new RegisterCommand("Test Co", "Admin", "admin@test.com", "Str0ng!Pass");
        var result = await handler.Handle(command, CancellationToken.None);

        result.Should().NotBeNull();
        result.Success.Should().BeTrue();
        result.AccessToken.Should().Be("access-token-123");
        result.RefreshToken.Should().Be("refresh-token-123");

        context.Companies.Should().HaveCount(1);
        context.Users.Should().HaveCount(1);
        context.CompanyMembers.Should().HaveCount(1);
        context.AuthSessions.Should().HaveCount(1);
    }

    [Fact]
    public async Task Handle_DuplicateEmail_ThrowsConflictException()
    {
        using var context = CreateContext();
        var (hasher, tokenService) = CreateMocks();
        var handler = new RegisterCommandHandler(context, hasher, tokenService);

        await handler.Handle(new RegisterCommand("Co1", "Admin1", "dup@test.com", "Pass1!"), CancellationToken.None);

        var act = () => handler.Handle(new RegisterCommand("Co2", "Admin2", "dup@test.com", "Pass2!"), CancellationToken.None);

        await act.Should().ThrowAsync<ConflictException>();
    }

    [Fact]
    public async Task Handle_LowercasesEmail()
    {
        using var context = CreateContext();
        var (hasher, tokenService) = CreateMocks();
        var handler = new RegisterCommandHandler(context, hasher, tokenService);

        await handler.Handle(new RegisterCommand("Test Co", "Admin", "Admin@Test.COM", "Str0ng!Pass"), CancellationToken.None);

        var user = await context.Users.FirstAsync();
        user.Email.Should().Be("admin@test.com");
    }
}

public class LoginCommandHandlerTests
{
    private ApplicationDbContext CreateContext() => TestDbFactory.Create();

    private async Task<(ApplicationDbContext context, IPasswordHasher hasher, ITokenService tokenService)> SeedUser(string email = "user@test.com")
    {
        var context = CreateContext();
        var hasher = Substitute.For<IPasswordHasher>();
        hasher.HashPassword(Arg.Any<string>()).Returns("$2a$11$hashedpassword");
        hasher.VerifyPassword(Arg.Any<string>(), Arg.Any<string>()).Returns(true);
        var tokenService = Substitute.For<ITokenService>();
        tokenService.GenerateRefreshToken().Returns("refresh-123");
        tokenService.GenerateAccessToken(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<SystemRole>())
            .Returns("access-123");
        tokenService.GenerateMfaToken(Arg.Any<Guid>()).Returns("mfa-123");

        var regHandler = new RegisterCommandHandler(context, hasher, tokenService);
        await regHandler.Handle(new RegisterCommand("Test Co", "User", email, "Password1!"), CancellationToken.None);

        return (context, hasher, tokenService);
    }

    [Fact]
    public async Task Handle_ValidLogin_ReturnsAccessToken()
    {
        var (context, hasher, tokenService) = await SeedUser();
        var handler = new LoginCommandHandler(context, hasher, tokenService);

        var result = await handler.Handle(new LoginCommand("user@test.com", "Password1!", null, null), CancellationToken.None);

        result.Should().NotBeNull();
        result.AccessToken.Should().Be("access-123");
        result.Success.Should().BeTrue();
        result.RequiresMfa.Should().BeFalse();
    }

    [Fact]
    public async Task Handle_InvalidEmail_ThrowsBusinessException()
    {
        var (context, _, tokenService) = await SeedUser();
        var handler = new LoginCommandHandler(context, Substitute.For<IPasswordHasher>(), tokenService);

        var act = () => handler.Handle(new LoginCommand("nouser@test.com", "Password1!", null, null), CancellationToken.None);

        await act.Should().ThrowAsync<BusinessException>();
    }

    [Fact]
    public async Task Handle_WrongPassword_ThrowsBusinessException()
    {
        var (context, hasher, tokenService) = await SeedUser();
        hasher.VerifyPassword(Arg.Any<string>(), Arg.Any<string>()).Returns(false);
        var handler = new LoginCommandHandler(context, hasher, tokenService);

        var act = () => handler.Handle(new LoginCommand("user@test.com", "WrongPass!", null, null), CancellationToken.None);

        await act.Should().ThrowAsync<BusinessException>();
    }

    [Fact]
    public async Task Handle_MfaEnabled_ReturnsMfaToken()
    {
        var (context, hasher, tokenService) = await SeedUser();
        var user = await context.Users.FirstAsync();
        user.EnableMfa("JBSWY3DPEHPK3PXP");
        await context.SaveChangesAsync();

        var handler = new LoginCommandHandler(context, hasher, tokenService);
        var result = await handler.Handle(new LoginCommand("user@test.com", "Password1!", null, null), CancellationToken.None);

        result.RequiresMfa.Should().BeTrue();
        result.MfaToken.Should().Be("mfa-123");
        result.AccessToken.Should().BeNull();
    }
}

public class RefreshTokenCommandHandlerTests
{
    private ApplicationDbContext CreateContext() => TestDbFactory.Create();

    [Fact]
    public async Task Handle_EmptyRefreshToken_ReturnsFailure()
    {
        using var context = CreateContext();
        var tokenService = Substitute.For<ITokenService>();
        var handler = new RefreshTokenCommandHandler(context, tokenService);

        var result = await handler.Handle(new RefreshTokenCommand("", null, null), CancellationToken.None);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("missing");
    }

    [Fact]
    public async Task Handle_NullRefreshToken_ReturnsFailure()
    {
        using var context = CreateContext();
        var tokenService = Substitute.For<ITokenService>();
        var handler = new RefreshTokenCommandHandler(context, tokenService);

        var result = await handler.Handle(new RefreshTokenCommand(null!, null, null), CancellationToken.None);

        result.Success.Should().BeFalse();
    }

    [Fact]
    public async Task Handle_InvalidRefreshToken_ReturnsFailure()
    {
        using var context = CreateContext();
        var tokenService = Substitute.For<ITokenService>();
        tokenService.GenerateRefreshToken().Returns("new-refresh");
        tokenService.GenerateAccessToken(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<SystemRole>())
            .Returns("new-access");
        var handler = new RefreshTokenCommandHandler(context, tokenService);

        var result = await handler.Handle(new RefreshTokenCommand("invalid-token", null, null), CancellationToken.None);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Invalid or expired");
    }
}