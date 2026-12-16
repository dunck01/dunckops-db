namespace DunckOps.Application.Common.Exceptions;

public sealed class GatewayTimeoutException(string message, string code = "service.gateway_timeout") : Exception(message)
{
    public string Code { get; } = code;
}
