using System.Security.Cryptography;
using System.Text;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Domain.Exceptions;
using Microsoft.Extensions.Configuration;

namespace DunckOps.Application.Commands.Auth;

// The first visitor of a fresh installation creates its administrator. An operator who wants to close that window
// can set DUNCKOPS_SETUP_TOKEN (32+ characters); then /setup also requires that token.
public static class SetupAuthorization
{
    private static string? ConfiguredToken(IConfiguration configuration) =>
        configuration["Setup:Token"] is { } setupToken && !string.IsNullOrWhiteSpace(setupToken)
            ? setupToken
            : configuration["DUNCKOPS_SETUP_TOKEN"] is { } envToken && !string.IsNullOrWhiteSpace(envToken) ? envToken : null;

    public static bool RequiresToken(IConfiguration configuration) => ConfiguredToken(configuration) is not null;

    // A token that is set but too short is a misconfiguration: keep the setup closed instead of ignoring it.
    public static bool IsAvailable(IConfiguration configuration) =>
        ConfiguredToken(configuration) is not { } token || token.Length >= 32;

    public static void Validate(IConfiguration configuration, string? suppliedToken)
    {
        var expected = ConfiguredToken(configuration);
        if (expected is null) return;
        if (expected.Length < 32 || string.IsNullOrWhiteSpace(suppliedToken)
            || !CryptographicOperations.FixedTimeEquals(
                SHA256.HashData(Encoding.UTF8.GetBytes(expected)),
                SHA256.HashData(Encoding.UTF8.GetBytes(suppliedToken))))
            throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Token de instalação inválido ou bootstrap indisponível.", "Invalid installation token or bootstrap unavailable."), "setup.token_invalid");
    }
}
