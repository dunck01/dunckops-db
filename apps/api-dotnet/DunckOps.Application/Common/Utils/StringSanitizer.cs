using System.Text.RegularExpressions;

namespace DunckOps.Application.Common.Utils;

public static partial class StringSanitizer
{
    [GeneratedRegex(@"\D")]
    private static partial Regex NonDigitRegex();

    /// <summary>
    /// Removes all non-digit characters from the input string.
    /// </summary>
    public static string? OnlyNumbers(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return input;

        return NonDigitRegex().Replace(input, string.Empty);
    }
}
