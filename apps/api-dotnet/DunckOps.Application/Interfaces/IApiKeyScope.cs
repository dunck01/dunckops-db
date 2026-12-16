using DunckOps.Domain.Enums;

namespace DunckOps.Application.Interfaces;

// Set when the request is authenticated by an API token: the token acts as its creator, never above RoleCap.
public interface IApiKeyScope
{
    CompanyRole? RoleCap { get; }
}

public sealed class NoApiKeyScope : IApiKeyScope
{
    public CompanyRole? RoleCap => null;
}
