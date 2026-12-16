using System.Security.Cryptography;
using System.Text;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Domain.Exceptions;
using Microsoft.Extensions.Configuration;

namespace DunckOps.Application.Commands.Auth;

public static class SetupAuthorization
{
    public static bool IsConfigured(IConfiguration configuration) =>
        (configuration["Setup:Token"] ?? configuration["DUNCKOPS_SETUP_TOKEN"]) is { Length: >= 32 } token
        && !string.IsNullOrWhiteSpace(token);

    public static void Validate(IConfiguration configuration, string? suppliedToken)
    {
        var expected = configuration["Setup:Token"] ?? configuration["DUNCKOPS_SETUP_TOKEN"];
        if (string.IsNullOrWhiteSpace(expected) || expected.Length < 32 || string.IsNullOrWhiteSpace(suppliedToken)
            || !CryptographicOperations.FixedTimeEquals(
                SHA256.HashData(Encoding.UTF8.GetBytes(expected)),
                SHA256.HashData(Encoding.UTF8.GetBytes(suppliedToken))))
            throw new ForbiddenException(DunckOps.Application.Common.Helpers.LocalizedText.Select("Token de instalação inválido ou bootstrap indisponível.", "Invalid installation token or bootstrap unavailable."), "setup.token_invalid");
    }
}
