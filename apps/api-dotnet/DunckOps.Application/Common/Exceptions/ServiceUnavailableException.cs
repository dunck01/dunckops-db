namespace DunckOps.Application.Common.Exceptions;

public class ServiceUnavailableException : Exception
{
    public string Code { get; }

    public ServiceUnavailableException(string message, string code = "service.unavailable", Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
    }
}
