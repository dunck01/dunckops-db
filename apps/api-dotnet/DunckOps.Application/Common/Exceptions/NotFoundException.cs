namespace DunckOps.Application.Common.Exceptions;

public class NotFoundException : Exception
{
    public string Code { get; }

    public NotFoundException(string message, string code = "not_found") : base(message)
    {
        Code = code;
    }
}
