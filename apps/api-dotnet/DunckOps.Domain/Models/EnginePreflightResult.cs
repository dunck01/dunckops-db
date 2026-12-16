namespace DunckOps.Domain.Models;

public record EnginePreflightCheck(string Code, string Severity, bool Passed, string Title,
    string Message, string Remediation);

public record EnginePreflightResult(bool Success, string? ErrorCode, string Message,
    IReadOnlyList<EnginePreflightCheck> Checks)
{
    public bool SupportsPitr => Success && Checks.Count > 0 && !Checks.Any(c => c.Severity == "blocking" && !c.Passed);
}
