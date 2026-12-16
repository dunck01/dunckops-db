using DunckOps.Domain.Models;

namespace DunckOps.Application.Interfaces;

public record MySqlConnectionParameters(string Engine, string Host, int Port, string DatabaseName,
    string Username, string Password, string TlsMode = "verify-full", string? AuthenticationSource = null)
{
    public override string ToString() => nameof(MySqlConnectionParameters);
}

public record MySqlConnectionDiagnosticResult(bool Success, string? ErrorCode, string Message,
    string Engine, EngineCapabilities Capabilities, EnginePreflightResult? Preflight = null);

public interface IMySqlConnectionDiagnostic
{
    Task<MySqlConnectionDiagnosticResult> TestAsync(MySqlConnectionParameters parameters, CancellationToken cancellationToken);
}
