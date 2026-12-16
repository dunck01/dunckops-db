using System;
using System.Collections.Generic;

namespace DunckOps.Application.DTOs;

public record DelayedStandbyStatusDto(
    Guid PrimaryDatabaseId,
    IReadOnlyList<DelayedStandbyItemDto> Items
);

public record DelayedStandbyItemDto(
    Guid DatabaseId,
    string Name,
    int ApplyDelaySeconds,
    bool ReplayPaused,
    DateTime? ReplayPausedAt,
    bool InRecovery,
    DateTime? LastReplayAt,
    string? ReplayLsn,
    int? LagSeconds,
    string? ConfiguredDelay,
    string Status
);

public record DelayedStandbyActionResultDto(
    bool Success,
    string Message,
    DelayedStandbyItemDto? Standby = null
);
