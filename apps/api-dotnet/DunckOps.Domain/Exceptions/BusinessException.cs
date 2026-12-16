using System;

namespace DunckOps.Domain.Exceptions;

public class BusinessException : Exception
{
    public string Code { get; }

    public BusinessException(string message) : base(message)
    {
        Code = "business.error";
    }

    public BusinessException(string message, Exception innerException) : base(message, innerException)
    {
        Code = "business.error";
    }

    public BusinessException(string message, string code) : base(message)
    {
        Code = code;
    }

    public BusinessException(string message, string code, Exception innerException) : base(message, innerException)
    {
        Code = code;
    }
}
