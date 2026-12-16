using System;
using System.Reflection;

namespace DunckOps.Application.Common.Utils;

public static class AppVersionResolver
{
    public static string GetCurrentVersion()
    {
        var version =
            Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ??
            Environment.GetEnvironmentVariable("APP_VERSION") ??
            Environment.GetEnvironmentVariable("DUNCKOPS_VERSION") ??
            Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ??
            "unknown";

        return string.IsNullOrWhiteSpace(version) ? "unknown" : version.Trim();
    }
}
