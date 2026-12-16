using System.Text.Json.Serialization;

namespace DunckOps.Domain.Enums;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum JobStatus
{
    Pending = 0,
    Running = 1,
    Completed = 2,
    Failed = 3,
    DeadLetter = 4,
    PauseRequested = 5,
    Paused = 6,
    CancellationRequested = 7,
    Cancelled = 8
}
