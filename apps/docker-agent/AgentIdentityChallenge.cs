using System.Text.RegularExpressions;

// Protocol building block only: the caller must authenticate the agent and the SSH host.
internal static class AgentIdentityChallenge
{
    internal sealed record Request(Guid CompanyId, Guid ServerId, Guid OperationId, Guid AttemptId, string? Nonce);

    public static IResult Respond(Request request, IConfiguration configuration, HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!bool.TryParse(configuration["AGENT_IDENTITY_CHALLENGE_ENABLED"], out var enabled) || !enabled)
            return Results.Json(new { code = "agent_identity.disabled" }, statusCode: StatusCodes.Status503ServiceUnavailable);
        if (!Guid.TryParseExact(configuration["AGENT_INSTANCE_ID"], "D", out var identity) || identity == Guid.Empty)
            return Results.Json(new { code = "agent_identity.unconfigured" }, statusCode: StatusCodes.Status503ServiceUnavailable);
        if (request.CompanyId == Guid.Empty || request.ServerId == Guid.Empty || request.OperationId == Guid.Empty ||
            request.AttemptId == Guid.Empty || request.Nonce is null ||
            !Regex.IsMatch(request.Nonce, @"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant))
            return Results.Json(new { code = "agent_identity.invalid_challenge" }, statusCode: StatusCodes.Status400BadRequest);

        return Results.Ok(new
        {
            protocolVersion = 1,
            agentInstanceId = identity,
            request.CompanyId,
            request.ServerId,
            request.OperationId,
            request.AttemptId,
            request.Nonce
        });
    }
}
