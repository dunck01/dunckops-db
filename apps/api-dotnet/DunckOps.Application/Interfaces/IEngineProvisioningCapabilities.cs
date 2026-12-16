namespace DunckOps.Application.Interfaces;


public sealed record EngineProvisioningCapability(string[]? Versions = null,
    bool EmptyProvisioning = false, bool LogicalCopy = false,
    string[]? CopyVersions = null, string? CopyScope = null, bool SchemaModules = false,
    string? Reason = null, bool OperatorTlsPolicyRequired = false,
    bool ProductionReady = false,
    // Offline diagnostics: engine images the agent looked for and could not find (pull disabled).
    string[]? MissingImages = null, bool? ImagePullAllowed = null);

public interface IEngineProvisioningCapabilities
{
    Task<IReadOnlyDictionary<string, EngineProvisioningCapability>> GetAsync(Guid companyId, CancellationToken cancellationToken);
}
