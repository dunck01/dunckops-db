using System;
using DunckOps.Domain.Entities;
using MediatR;

namespace DunckOps.Application.Commands.Restores;

public record CreateRestoreJobCommand(
    Guid CompanyId,
    Guid UserId,
    Guid DatabaseInstanceId,
    string RestorePoint,
    string TargetName,
    string? TargetConnectionString = null,
    string? TargetDataDirectory = null,
    string? SourceDataDirectory = null,
    bool IsClone = false,
    string? BranchDatabaseName = null,
    string? BranchUsername = null,
    string? BranchPassword = null,
    string? BranchSourceMode = null,
    Guid? SourceBackupId = null
) : IRequest<RestoreJob>;
