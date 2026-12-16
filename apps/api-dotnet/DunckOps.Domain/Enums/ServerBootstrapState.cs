namespace DunckOps.Domain.Enums;

public enum ServerBootstrapState
{
    Reserved,
    Executing,
    Verifying,
    OutcomeUnknown,
    ReconciliationRequired,
    Completed
}
