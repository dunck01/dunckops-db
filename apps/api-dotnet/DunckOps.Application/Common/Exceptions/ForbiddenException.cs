namespace DunckOps.Application.Common.Exceptions;

public class ForbiddenException : Exception
{
    public string Code { get; }

    public ForbiddenException(string message = "Acesso negado.", string code = "forbidden") : base(message)
    {
        Code = code;
    }
}
