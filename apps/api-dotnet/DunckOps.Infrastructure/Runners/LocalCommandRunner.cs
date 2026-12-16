using System.Diagnostics;
using System.Globalization;
using System.Text;
using DunckOps.Application.Interfaces;

namespace DunckOps.Infrastructure.Runners;

public interface ILocalCommandRunner
{
    Task<RunnerResult> RunCommandAsync(string command, CancellationToken cancellationToken);
}

public class LocalCommandRunner : ILocalCommandRunner
{
    static LocalCommandRunner()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public async Task<RunnerResult> RunCommandAsync(string command, CancellationToken cancellationToken)
    {
        var startInfo = CreateStartInfo(command);

        using var process = new Process
        {
            StartInfo = startInfo,
            EnableRaisingEvents = true
        };

        if (!process.Start())
        {
            throw new InvalidOperationException("Failed to start local command process.");
        }

        using var cancellationRegistration = cancellationToken.Register(() =>
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Best effort only.
            }
        });

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        await process.WaitForExitAsync(cancellationToken);

        var stdout = await stdoutTask;
        var stderr = await stderrTask;

        var normalizedError = NormalizeErrorMessage(process.ExitCode, stderr, command);
        return new RunnerResult(process.ExitCode, stdout.Trim(), normalizedError ?? stderr.Trim(), string.Empty);
    }

    private static ProcessStartInfo CreateStartInfo(string command)
    {
        var encoding = GetConsoleEncoding();

        if (OperatingSystem.IsWindows())
        {
            return new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/d /s /c \"{EscapeForCmd(command)}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = encoding,
                StandardErrorEncoding = encoding,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Environment.CurrentDirectory
            };
        }

        return new ProcessStartInfo
        {
            FileName = "/bin/sh",
            Arguments = $"-c {QuoteForShell(command)}",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = encoding,
            StandardErrorEncoding = encoding,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Environment.CurrentDirectory
        };
    }

    private static Encoding GetConsoleEncoding()
    {
        if (OperatingSystem.IsWindows())
        {
            return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        }

        return Encoding.UTF8;
    }

    private static string? NormalizeErrorMessage(int exitCode, string stderr, string command)
    {
        if (!TryGetExecutableName(command, out var executable))
        {
            return null;
        }

        var normalized = stderr.ToLowerInvariant();
        var commandNotFound =
            exitCode == 9009 ||
            exitCode == 127 ||
            normalized.Contains("not recognized") ||
            normalized.Contains("não é reconhecido") ||
            normalized.Contains("command not found") ||
            normalized.Contains("not found");

        if (!commandNotFound)
        {
            return null;
        }

        return $"O comando '{executable}' não está disponível no ambiente local. Instale o binário correspondente ou configure a execução remota via servidor.";
    }

    private static bool TryGetExecutableName(string command, out string executable)
    {
        executable = string.Empty;

        if (string.IsNullOrWhiteSpace(command))
        {
            return false;
        }

        var trimmed = command.TrimStart();
        if (trimmed.Length == 0)
        {
            return false;
        }

        var index = 0;
        if (trimmed[0] == '"' || trimmed[0] == '\'')
        {
            var quote = trimmed[0];
            index = trimmed.IndexOf(quote, 1);
            if (index < 0)
            {
                return false;
            }

            executable = trimmed.Substring(1, index - 1);
        }
        else
        {
            while (index < trimmed.Length && !char.IsWhiteSpace(trimmed[index]))
            {
                index++;
            }

            executable = trimmed[..index];
        }

        executable = executable.Trim();
        if (string.IsNullOrWhiteSpace(executable))
        {
            return false;
        }

        executable = Path.GetFileNameWithoutExtension(executable);
        return !string.IsNullOrWhiteSpace(executable);
    }

    private static string EscapeForCmd(string command)
    {
        return command.Replace("\"", "\"\"");
    }

    private static string QuoteForShell(string command)
    {
        if (string.IsNullOrEmpty(command))
        {
            return "''";
        }

        return "'" + command.Replace("'", "'\"'\"'") + "'";
    }
}
