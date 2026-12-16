namespace DunckOps.Application.Common.Interfaces;

public interface IAuditableCommand
{
    string ActionName { get; }
    string EntityType { get; }
    System.Guid? EntityId { get; }
    object? AuditMetadata => null;
    object? AuditResultMetadata(object? response) => null;
    string? IpAddress => null;
    string? UserAgent => null;
}
