namespace DunckOps.Application.Common.Notifications;

public record ErrorNotification(
    string Source,
    string Message,
    string Code,
    int StatusCode,
    string TraceId,
    string? Path = null,
    string? Method = null,
    string? ExceptionType = null);
