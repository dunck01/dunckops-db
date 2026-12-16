using MediatR;

namespace DunckOps.Application.Commands.Backups;

public record StartBackupCommand(Guid CompanyId, Guid UserId, Guid DatabaseInstanceId, string? BackupType) : IRequest<string>;
