using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DunckOps.Infrastructure.Services;

// Validates the protocol response only. It does not establish an SSH tunnel, authenticate a host,
// check a credential or authorize activation; those are separate mandatory preconditions.
internal static class AgentIdentityChallengeVerifier
{
    internal sealed record Challenge(Guid CompanyId, Guid ServerId, Guid OperationId, Guid AttemptId, string Nonce)
    {
        public override string ToString() => nameof(Challenge);
    }

    public static Challenge Create(Guid companyId, Guid serverId, Guid operationId, Guid attemptId)
    {
        if (companyId == Guid.Empty || serverId == Guid.Empty || operationId == Guid.Empty || attemptId == Guid.Empty)
            throw new ArgumentException("Invalid challenge context.");
        return new Challenge(companyId, serverId, operationId, attemptId,
            Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)));
    }

    public static bool Matches(ReadOnlyMemory<byte> body, Challenge challenge, Guid expectedAgentId)
    {
        if (body.IsEmpty || body.Length > 4096 || expectedAgentId == Guid.Empty || challenge.CompanyId == Guid.Empty ||
            challenge.ServerId == Guid.Empty || challenge.OperationId == Guid.Empty || challenge.AttemptId == Guid.Empty ||
            challenge.Nonce is null || challenge.Nonce.Length != 64)
            return false;

        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 4 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in root.EnumerateObject())
                if (!names.Add(property.Name)) return false;
            if (names.Count != 7 || !names.SetEquals(["protocolVersion", "agentInstanceId", "companyId", "serverId", "operationId", "attemptId", "nonce"]))
                return false;
            if (!root.GetProperty("protocolVersion").TryGetInt32(out var version) || version != 1 ||
                !MatchesGuid(root.GetProperty("agentInstanceId"), expectedAgentId) ||
                !MatchesGuid(root.GetProperty("companyId"), challenge.CompanyId) ||
                !MatchesGuid(root.GetProperty("serverId"), challenge.ServerId) ||
                !MatchesGuid(root.GetProperty("operationId"), challenge.OperationId) ||
                !MatchesGuid(root.GetProperty("attemptId"), challenge.AttemptId))
                return false;
            var nonceElement = root.GetProperty("nonce");
            if (nonceElement.ValueKind != JsonValueKind.String || nonceElement.GetString() is not { Length: 64 } received)
                return false;
            return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(received), Encoding.UTF8.GetBytes(challenge.Nonce));
        }
        catch (JsonException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (FormatException) { return false; }
    }

    private static bool MatchesGuid(JsonElement value, Guid expected) =>
        value.ValueKind == JsonValueKind.String && value.TryGetGuid(out var actual) && actual == expected;
}
