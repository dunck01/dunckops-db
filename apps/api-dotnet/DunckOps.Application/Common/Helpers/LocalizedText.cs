using System.Globalization;

namespace DunckOps.Application.Common.Helpers;

public static class LocalizedText
{
    public static string Select(string portuguese, string english) =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "pt" ? portuguese : english;
}
