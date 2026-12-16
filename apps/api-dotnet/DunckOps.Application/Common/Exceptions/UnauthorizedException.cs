namespace DunckOps.Application.Common.Exceptions;

public class UnauthorizedException : Exception
{
    public string Code { get; }

    public UnauthorizedException(string message = "Autenticação necessária.", string code = "unauthorized") : base(message)
    {
        Code = code;
    }
}
