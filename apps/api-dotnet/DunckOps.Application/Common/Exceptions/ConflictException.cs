namespace DunckOps.Application.Common.Exceptions;

public class ConflictException : Exception
{
    public string Code { get; }

    public ConflictException(string message, string code = "conflict") : base(message)
    {
        Code = code;
    }
}
